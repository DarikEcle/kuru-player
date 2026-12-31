

import org.cybergarage.upnp.Action;
import org.cybergarage.upnp.Argument;
import org.cybergarage.upnp.Service;
import org.cybergarage.upnp.StateVariable;
import org.cybergarage.upnp.control.ActionListener;
import org.cybergarage.upnp.std.av.renderer.AVTransport;
import org.cybergarage.upnp.std.av.renderer.ConnectionManager;
import org.cybergarage.upnp.std.av.renderer.MediaRenderer;
import org.cybergarage.upnp.std.av.renderer.RenderingControl;

import org.json.JSONObject;

/**
 * UPnP / UPnP MediaRenderer receiver (CyberLink, unmodified, BSD-3-Clause).
 * Receives control-point streams and dispatches them to AmbientUpnp in Unity.
 */
public final class AmbientUpnpRenderer {
    private static final String TAG = "AmbientUpnp";

    private static volatile MediaRenderer renderer;
    private static volatile android.net.wifi.WifiManager.MulticastLock multicastLock;
    private static volatile boolean starting;
    private static volatile boolean startWanted;
    private static String currentUri = "";
    private static String currentMetadata = "";
    private static String nextUri = "";
    private static String nextMetadata = "";

    // Mirrors pushed from Unity, and defaults that keep a fresh controller
    // happy before the first frame is loaded.
    private static volatile String transportState = "STOPPED";
    private static volatile double positionSeconds = 0.0;
    private static volatile double durationSeconds = 0.0;
    private static volatile int volume = 50;
    private static volatile boolean muted = false;

    private static final String SINK_PROTOCOL_INFO =
            "http-get:*:video/mp4:*,http-get:*:video/x-matroska:*,"
            + "http-get:*:video/webm:*,http-get:*:video/mp2t:*,"
            + "http-get:*:video/mpeg:*,http-get:*:audio/mpeg:*,"
            + "http-get:*:audio/mp4:*,http-get:*:audio/flac:*,"
            + "http-get:*:image/jpeg:*,http-get:*:image/png:*";

    private AmbientUpnpRenderer() { }

    public static boolean start(String name) {
        return start(name, null);
    }

    /**
     * Starts the renderer on a background thread and returns immediately.
     * Building CyberLink's MediaRenderer + HTTP/SSDP server takes ~1.3 s;
     * running it on the Unity main thread froze the launch UI. Callers poll
     * {@link #isRunning()} / {@link #isStarting()}.
     */
    public static void startAsync(final String name, final String udn) {
        synchronized (AmbientUpnpRenderer.class) {
            if (renderer != null) return;
            if (starting) {
                // Re-enable an attempt that stop() cancelled while its
                // worker was still building the renderer.
                startWanted = true;
                return;
            }
            starting = true;
            startWanted = true;
        }

        Thread worker = new Thread(new Runnable() {
            @Override
            public void run() {
                try {
                    android.os.Process.setThreadPriority(android.os.Process.THREAD_PRIORITY_BACKGROUND);
                } catch (Throwable ignore) { }
                startWorker(name, udn);
            }
        }, "AmbientUpnpStart");
        worker.setDaemon(true);
        worker.start();
    }

    /**
     * Synchronous variant, kept for non-Unity callers / adb tests. Unity uses
     * {@link #startAsync(String, String)} so the main thread never blocks.
     */
    public static boolean start(String name, String udn) {
        synchronized (AmbientUpnpRenderer.class) {
            if (renderer != null) return true;
            if (starting) {
                startWanted = true;
                return false;
            }
            starting = true;
            startWanted = true;
        }
        return startWorker(name, udn);
    }

    /**
     * Starts the renderer. {@code udn} keeps the device identity stable across
     * launches; without it a new UUID is generated each start and control
     * points accumulate duplicate entries.
     * Runs on the background start worker (or on the caller for sync start).
     */
    private static boolean startWorker(String name, String udn) {
        final long startedAt = System.currentTimeMillis();
        MediaRenderer created = null;
        android.net.wifi.WifiManager.MulticastLock lock = null;
        try {
            try {
                if (System.getProperty(org.cybergarage.upnp.UPnP.XML_CLASS_PROPERTTY) == null)
                    System.setProperty(org.cybergarage.upnp.UPnP.XML_CLASS_PROPERTTY,
                            "org.cybergarage.xml.parser.JaxpParser");
            } catch (Throwable ignore) { }

            String rendererName = name == null || name.trim().isEmpty() ? "KuruPlayer" : name.trim();

            // The library's own XML parser asks for the Java-SE
            // "secure-processing" feature, which Android rejects, so
            // MediaRenderer.<init> used to throw before it ever listened on
            // the network (that is why no controller could see the headset).
            // Install the pull parser used by the controller side instead.
            try {
                org.cybergarage.upnp.UPnP.setXMLParser(new AmbientUpnpController.AndroidParser());
            } catch (Throwable parserError) {
                log("parser install failed " + parserError);
            }

            // CyberLink 2.2.0 skeleton says MediaRender:1, while its
            // DEVICE_TYPE (and UPnP controllers) use MediaRenderer:1.
            // Supply corrected description + unmodified SCPD; do not patch
            // the third-party library itself.
            String deviceUdn = udn == null ? "" : udn.trim();
            if (deviceUdn.isEmpty())
                deviceUdn = "uuid:" + java.util.UUID.randomUUID().toString();
            else if (!deviceUdn.startsWith("uuid:"))
                deviceUdn = "uuid:" + deviceUdn;

            // The CyberLink skeleton only carries serviceType/serviceId:
            // without SCPDURL/controlURL/eventSubURL a control point can
            // discover the device but cannot fetch a service description or
            // send a single action. Add the three URLs for every service.
            String description = MediaRenderer.DESCRIPTION
                    .replace("MediaRender:1", "MediaRenderer:1")
                    .replace("Cyber Garage Media Render", rendererName)
                    .replace("<manufacturer>Cyber Garage</manufacturer>",
                            "<manufacturer>KuruPlayer</manufacturer>")
                    .replace("Provides content through UPnP ContentDirectory service", rendererName + " UPnP renderer")
                    .replace("uuid:362d9414-31a0-48b6-b684-2b4bd38391d0",
                            deviceUdn)
                    .replace("<serviceId>RenderingControl</serviceId>",
                            serviceUrls("RenderingControl"))
                    .replace("<serviceId>ConnectionManager</serviceId>",
                            serviceUrls("ConnectionManager"))
                    .replace("<serviceId>AVTransport</serviceId>",
                            serviceUrls("AVTransport"));
            // CyberLink's AVTransport SCPD only allows STOPPED/PLAYING for
            // TransportState, yet Pause must report PAUSED_PLAYBACK. Add the
            // standard values so control points accept the state instead of
            // treating the answer as invalid.
            String avtScpd = AVTransport.SCPD
                    .replace("<allowedValue>STOPPED</allowedValue>",
                            "<allowedValue>NO_MEDIA_PRESENT</allowedValue><allowedValue>STOPPED</allowedValue>")
                    .replace("<allowedValue>PLAYING</allowedValue>",
                            "<allowedValue>PLAYING</allowedValue><allowedValue>PAUSED_PLAYBACK</allowedValue>"
                                    + "<allowedValue>TRANSITIONING</allowedValue>");

            created = new MediaRenderer(
                    description,
                    RenderingControl.SCPD,
                    ConnectionManager.SCPD,
                    avtScpd);
            created.setFriendlyName(rendererName);

            String localAddress = localIpv4();
            if (!localAddress.isEmpty()) created.setInterfaceAddress(localAddress);

            // MediaRenderer overrides setActionListener() and only keeps the
            // reference for itself, while control requests run through each
            // Action's own listener. Apply it per service or every action
            // (Play, SetAVTransportURI, GetTransportInfo...) answers 401.
            ActionListener listener = new ActionListener() {
                public boolean actionControlReceived(Action action) {
                    return onAction(action);
                }
            };
            created.setActionListener(listener);
            org.cybergarage.upnp.ServiceList serviceList = created.getServiceList();
            for (int i = 0; i < serviceList.size(); i++) {
                org.cybergarage.upnp.Service service = serviceList.getService(i);
                if (service != null) service.setActionListener(listener);
            }

            lock = acquireMulticastLock();
            created.start();
            if (!created.isRunning()) {
                log("start failed: renderer.isRunning()==false");
                try { created.stop(); } catch (Throwable ignore) { }
                created = null;
                releaseMulticastLock(lock);
                lock = null;
            } else {
                MediaRenderer published;
                synchronized (AmbientUpnpRenderer.class) {
                    if (startWanted) {
                        renderer = created;
                        multicastLock = lock;
                        startWanted = false;
                        starting = false;
                        published = created;
                    } else {
                        // stop() cancelled the start while it was building.
                        starting = false;
                        published = null;
                    }
                }

                if (published != null) {
                    setTransportState("STOPPED");
                    log("started renderer=" + published.getFriendlyName()
                            + " deviceType=" + MediaRenderer.DEVICE_TYPE
                            + " interface=" + published.getInterfaceAddress()
                            + " httpPort=" + published.getHTTPPort()
                            + " location=" + published.getLocationURL(published.getInterfaceAddress())
                            + " (" + (System.currentTimeMillis() - startedAt) + " ms)");
                    return true;
                }

                log("start cancelled");
                try { created.stop(); } catch (Throwable ignore) { }
                releaseMulticastLock(lock);
                return false;
            }
        } catch (Throwable t) {
            log("start failed " + fullStack(t));
            if (created != null) {
                try { created.stop(); } catch (Throwable ignore) { }
            }
            if (lock != null) releaseMulticastLock(lock);
        }

        synchronized (AmbientUpnpRenderer.class) {
            startWanted = false;
            starting = false;
        }
        return false;
    }

    /**
     * Service description with the URLs a controller needs to read the SCPD,
     * post actions and subscribe to events. CyberLink matches these URLs
     * verbatim, so they must stay in sync with the names used above.
     */
    private static String serviceUrls(String id) {
        return "<serviceId>urn:upnp-org:serviceId:" + id + "</serviceId>\n"
                + "            <SCPDURL>/scpd/" + id + ".xml</SCPDURL>\n"
                + "            <controlURL>/control/" + id + "</controlURL>\n"
                + "            <eventSubURL>/event/" + id + "</eventSubURL>";
    }

    public static void stop() {
        MediaRenderer toStop;
        android.net.wifi.WifiManager.MulticastLock lock;
        synchronized (AmbientUpnpRenderer.class) {
            startWanted = false;
            toStop = renderer;
            renderer = null;
            lock = multicastLock;
            multicastLock = null;
        }
        if (toStop != null) {
            try { toStop.stop(); } catch (Throwable t) { log("stop failed " + t); }
        }
        releaseMulticastLock(lock);
        currentUri = "";
        currentMetadata = "";
        nextUri = "";
        nextMetadata = "";

        // Stopping the receiver (shutdown, or the window's toggle) must not
        // stop what is playing on the headset itself. A control point's own
        // AVTransport Stop is dispatched from onAction, not from here.
    }

    public static boolean isRunning() { return renderer != null; }

    /** True while a start worker is still building the renderer. */
    public static boolean isStarting() {
        synchronized (AmbientUpnpRenderer.class) {
            return starting && startWanted;
        }
    }
    public static String currentUri() { return currentUri; }

    private static boolean onAction(Action action) {
        try {
            if (action == null || action.getName() == null) return false;
            String name = action.getName();
            log("action " + name);

            if (name.equals(AVTransport.SETAVTRANSPORTURI)) {
                currentUri = value(action, AVTransport.CURRENTURI);
                currentMetadata = value(action, AVTransport.CURRENTURIMETADATA);
                positionSeconds = 0.0;
                durationSeconds = 0.0;
                setState("AVTransportURI", currentUri);
                setState("AVTransportURIMetaData", currentMetadata);
                setState("CurrentTrackURI", currentUri);
                setState("CurrentTrackMetaData", currentMetadata);
                sendUri("OnUPnPSetUri", currentUri, currentMetadata);
                return true;
            }

            if (name.equals(AVTransport.SETNEXTAVTRANSPORTURI)) {
                nextUri = value(action, AVTransport.NEXTURI);
                nextMetadata = value(action, AVTransport.NEXTURIMETADATA);
                setState("NextAVTransportURI", nextUri);
                setState("NextAVTransportURIMetaData", nextMetadata);
                return true;
            }

            if (name.equals(AVTransport.PLAY)) {
                transportState = "PLAYING";
                setTransportState(transportState);
                send("OnUPnPPlay", "");
                return true;
            }

            if (name.equals(AVTransport.PAUSE)) {
                transportState = "PAUSED_PLAYBACK";
                setTransportState(transportState);
                send("OnUPnPPause", "");
                return true;
            }

            if (name.equals(AVTransport.STOP)) {
                transportState = "STOPPED";
                positionSeconds = 0.0;
                setTransportState(transportState);
                send("OnUPnPStop", "");
                return true;
            }

            if (name.equals(AVTransport.SEEK)) {
                String unit = value(action, "Unit");
                String target = value(action, "Target");

                if (!unit.isEmpty() && !"REL_TIME".equalsIgnoreCase(unit) &&
                        !"ABS_TIME".equalsIgnoreCase(unit)) {
                    // Track numbers and byte seeks are not supported; report
                    // it instead of pretending the seek worked.
                    action.setStatus(710, "Seek mode not supported");
                    return false;
                }

                double seconds = parseClock(target);
                if (seconds >= 0.0) positionSeconds = seconds;

                JSONObject seek = new JSONObject();
                seek.put("unit", unit);
                seek.put("target", target);
                send("OnUPnPSeek", seek.toString());
                return true;
            }

            // Controllers poll these to draw a progress bar and volume
            // slider. Answering them is what makes the headset usable as a
            // cast target, not just visible in the device list.
            if (name.equals("GetTransportInfo")) {
                action.setArgumentValue("CurrentTransportState", transportState);
                action.setArgumentValue("CurrentTransportStatus", "OK");
                action.setArgumentValue("CurrentSpeed", "1");
                return true;
            }

            if (name.equals("GetPositionInfo")) {
                action.setArgumentValue("Track", "1");
                action.setArgumentValue("TrackDuration", clock(durationSeconds));
                action.setArgumentValue("TrackMetaData", currentMetadata);
                action.setArgumentValue("TrackURI", currentUri);
                action.setArgumentValue("RelTime", clock(positionSeconds));
                action.setArgumentValue("AbsTime", clock(positionSeconds));
                action.setArgumentValue("RelCount", "2147483647");
                action.setArgumentValue("AbsCount", "2147483647");
                return true;
            }

            if (name.equals("GetMediaInfo")) {
                action.setArgumentValue("NrTracks", currentUri.isEmpty() ? "0" : "1");
                action.setArgumentValue("MediaDuration", clock(durationSeconds));
                action.setArgumentValue("CurrentURI", currentUri);
                action.setArgumentValue("CurrentURIMetaData", currentMetadata);
                action.setArgumentValue("NextURI", nextUri);
                action.setArgumentValue("NextURIMetaData", nextMetadata);
                action.setArgumentValue("PlayMedium", "NETWORK");
                action.setArgumentValue("RecordMedium", "NOT_IMPLEMENTED");
                action.setArgumentValue("WriteStatus", "NOT_IMPLEMENTED");
                return true;
            }

            if (name.equals("GetTransportSettings")) {
                action.setArgumentValue("PlayMode", "NORMAL");
                action.setArgumentValue("RecQualityMode", "NOT_IMPLEMENTED");
                return true;
            }

            if (name.equals("GetCurrentTransportActions")) {
                action.setArgumentValue("Actions", "Play,Stop,Pause,Seek");
                return true;
            }

            if (name.equals("GetDeviceCapabilities")) {
                action.setArgumentValue("PlayMedia", "NETWORK");
                action.setArgumentValue("RecMedia", "NOT_IMPLEMENTED");
                action.setArgumentValue("RecQualityModes", "NOT_IMPLEMENTED");
                return true;
            }

            if (name.equals("GetVolume")) {
                action.setArgumentValue("CurrentVolume", Integer.toString(volume));
                return true;
            }

            if (name.equals("SetVolume")) {
                volume = clampVolume(value(action, "DesiredVolume"));
                send("OnUPnPVolume", Integer.toString(volume));
                return true;
            }

            if (name.equals("GetMute")) {
                action.setArgumentValue("CurrentMute", muted ? "1" : "0");
                return true;
            }

            if (name.equals("SetMute")) {
                muted = "1".equals(value(action, "DesiredMute").trim());
                send("OnUPnPMute", muted ? "1" : "0");
                return true;
            }

            if (name.equals("GetProtocolInfo")) {
                action.setArgumentValue("Source", "");
                action.setArgumentValue("Sink", SINK_PROTOCOL_INFO);
                return true;
            }

            if (name.equals("GetCurrentConnectionIDs")) {
                action.setArgumentValue("ConnectionIDs", "0");
                return true;
            }

            if (name.equals("GetCurrentConnectionInfo")) {
                action.setArgumentValue("RcsID", "0");
                action.setArgumentValue("AVTransportID", "0");
                action.setArgumentValue("ProtocolInfo", "");
                action.setArgumentValue("PeerConnectionManager", "");
                action.setArgumentValue("PeerConnectionID", "-1");
                action.setArgumentValue("Direction", "Input");
                action.setArgumentValue("Status", "OK");
                return true;
            }

            return true;
        } catch (Throwable t) {
            log("action failed " + fullStack(t));
            try { action.setStatus(501, t.getClass().getSimpleName()); } catch (Throwable ignore) { }
            return false;
        }
    }

    /** Position/duration/state pushed from Unity once per second. */
    public static void setPlayback(double position, double duration, String state) {
        if (position >= 0.0) positionSeconds = position;
        if (duration > 0.0) durationSeconds = duration;

        if (state != null && !state.isEmpty() && !state.equals(transportState)) {
            transportState = state;
            setTransportState(state);
        }
    }

    /** Volume mirrored from the app's own slider. */
    public static void setVolume(int percent, boolean isMuted) {
        volume = clampVolume(Integer.toString(percent));
        muted = isMuted;
    }

    private static int clampVolume(String text) {
        try {
            int value = Integer.parseInt(text.trim());
            return Math.max(0, Math.min(100, value));
        } catch (Throwable ignore) { return volume; }
    }

    private static double parseClock(String text) {
        try {
            String[] parts = (text == null ? "" : text.trim()).split(":");
            if (parts.length == 3)
                return Double.parseDouble(parts[0]) * 3600.0
                        + Double.parseDouble(parts[1]) * 60.0
                        + Double.parseDouble(parts[2]);
            if (parts.length == 2)
                return Double.parseDouble(parts[0]) * 60.0 + Double.parseDouble(parts[1]);
            if (parts.length == 1 && !parts[0].isEmpty())
                return Double.parseDouble(parts[0]);
        } catch (Throwable ignore) { }
        return -1.0;
    }

    private static String clock(double seconds) {
        long total = (long) Math.max(0.0, seconds);
        return String.format(java.util.Locale.US, "%02d:%02d:%02d",
                total / 3600, (total / 60) % 60, total % 60);
    }

    private static void sendUri(String method, String uri, String metadata) {
        try {
            JSONObject payload = new JSONObject();
            payload.put("uri", uri == null ? "" : uri);
            payload.put("metadata", metadata == null ? "" : metadata);
            send(method, payload.toString());
        } catch (Throwable t) { log("sendUri failed " + t); }
    }

    private static void send(String method, String payload) {
        try {
            Class<?> player = Class.forName("com.unity3d.player.UnityPlayer");
            java.lang.reflect.Method sendMessage =
                    player.getMethod("UnitySendMessage", String.class, String.class, String.class);
            // Must match PlayerBootstrap's GameObject name exactly; this is
            // case-sensitive and a mismatch silently drops every action.
            sendMessage.invoke(null, "AmbientUPnP", method, payload == null ? "" : payload);
        } catch (Throwable t) {
            log("UnitySendMessage " + method + " failed " + t);
        }
    }

    private static String value(Action action, String name) {
        try {
            Argument argument = action.getArgument(name);
            if (argument == null) return "";
            String value = argument.getValue();
            return value == null ? "" : value;
        } catch (Throwable t) { return ""; }
    }

    private static void setTransportState(String state) { setState("TransportState", state); }

    private static void setState(String name, String value) {
        try {
            if (renderer == null) return;
            Service service = renderer.getService(AVTransport.SERVICE_TYPE);
            if (service == null) return;
            StateVariable var = service.getStateVariable(name);
            if (var != null) var.setValue(value == null ? "" : value);
        } catch (Throwable t) { log("setState " + name + " failed " + t); }
    }

    private static android.content.Context context() {
        try {
            Class<?> up = Class.forName("com.unity3d.player.UnityPlayer");
            Object activity = up.getField("currentActivity").get(null);
            return activity instanceof android.content.Context ? (android.content.Context) activity : null;
        } catch (Throwable ignore) { return null; }
    }

    /** Prefer WiFi IPv4; CyberLink otherwise picks address index 0 (often wrong on Quest). */
    private static String localIpv4() {
        try {
            android.content.Context ctx = context();
            if (ctx != null) {
                android.net.wifi.WifiManager wifi =
                        (android.net.wifi.WifiManager) ctx.getApplicationContext()
                                .getSystemService(android.content.Context.WIFI_SERVICE);
                if (wifi != null) {
                    android.net.wifi.WifiInfo info = wifi.getConnectionInfo();
                    if (info != null && info.getIpAddress() != 0) {
                        int ip = info.getIpAddress();
                        return (ip & 0xff) + "." + ((ip >> 8) & 0xff) + "."
                                + ((ip >> 16) & 0xff) + "." + ((ip >> 24) & 0xff);
                    }
                }
            }
        } catch (Throwable ignore) { }

        try {
            String fallback = "";
            java.util.Enumeration<java.net.NetworkInterface> interfaces =
                    java.net.NetworkInterface.getNetworkInterfaces();
            if (interfaces == null) return "";
            while (interfaces.hasMoreElements()) {
                java.net.NetworkInterface ni = interfaces.nextElement();
                if (ni == null || !ni.isUp() || ni.isLoopback()) continue;
                java.util.Enumeration<java.net.InetAddress> addresses = ni.getInetAddresses();
                while (addresses != null && addresses.hasMoreElements()) {
                    java.net.InetAddress address = addresses.nextElement();
                    if (!(address instanceof java.net.Inet4Address)) continue;
                    if (address.isLoopbackAddress() || address.isLinkLocalAddress()) continue;
                    String ip = address.getHostAddress();
                    if (ip == null || ip.isEmpty() || ip.startsWith("127.")) continue;
                    if (address.isSiteLocalAddress()) return ip;
                    if (fallback.isEmpty()) fallback = ip;
                }
            }
            return fallback;
        } catch (Throwable ignore) { return ""; }
    }

    private static android.net.wifi.WifiManager.MulticastLock acquireMulticastLock() {
        try {
            android.content.Context ctx = context();
            if (ctx == null) return null;
            android.net.wifi.WifiManager wifi =
                    (android.net.wifi.WifiManager) ctx.getApplicationContext().getSystemService(android.content.Context.WIFI_SERVICE);
            if (wifi == null) return null;
            android.net.wifi.WifiManager.MulticastLock lock =
                    wifi.createMulticastLock("AmbientUpnp");
            lock.setReferenceCounted(false);
            lock.acquire();
            return lock;
        } catch (Throwable t) { log("multicast lock failed " + t); return null; }
    }

    private static void releaseMulticastLock(android.net.wifi.WifiManager.MulticastLock lock) {
        try { if (lock != null && lock.isHeld()) lock.release(); } catch (Throwable ignore) { }
    }

    private static void log(String message) { android.util.Log.i(TAG, message); }

    private static String fullStack(Throwable t) {
        if (t == null) return "";
        java.io.StringWriter sw = new java.io.StringWriter();
        java.io.PrintWriter pw = new java.io.PrintWriter(sw);
        try { t.printStackTrace(pw); pw.flush(); } catch (Throwable ignore) { }
        return sw.toString();
    }
}
