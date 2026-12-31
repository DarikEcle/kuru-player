import android.content.Context;
import android.content.Intent;
import android.content.IntentFilter;
import android.os.BatteryManager;
import android.util.Log;

import java.io.BufferedReader;
import java.io.File;
import java.io.FileReader;
import java.util.Locale;

/**
 * Best-effort USB temperature reader for the HUD.
 *
 * The Qualcomm/Thermal HAL exposes a "usb" (and "usb-conn") sensor in
 * dumpsys thermalservice, but on Horizon OS / Android 14 third-party apps are
 * denied both the sysfs thermal nodes (SELinux EACCES) and dumpsys
 * (android.permission.DUMP). This helper still tries readable USB sysfs nodes
 * first (in case an OS build allows them), then falls back to the battery /
 * charging temperature from the sticky BATTERY_CHANGED broadcast, which is the
 * value the USB/charger thermal zone tracks closely on Quest.
 */
public final class AmbientUsbTemp {
    private static final String TAG = "KuruPlayer";
    private static final long SYSFS_RETRY_MS = 60_000L;

    private static volatile String source = "";
    private static long sysfsNextTryAt;
    private static String loggedSource = "";

    private AmbientUsbTemp() {
    }

    public static String source() {
        return source;
    }

    /** Temperature in Celsius, or NaN when neither USB sysfs nor battery reports one. */
    public static float readCelsius() {
        long now = System.currentTimeMillis();
        if (now >= sysfsNextTryAt) {
            float usb = readUsbSysfs();
            if (!Float.isNaN(usb)) {
                publish("usb", usb);
                return usb;
            }
            sysfsNextTryAt = now + SYSFS_RETRY_MS;
        }

        float battery = readBatteryCelsius();
        if (!Float.isNaN(battery)) {
            publish("battery", battery);
            return battery;
        }
        return Float.NaN;
    }

    private static void publish(String newSource, float value) {
        source = newSource;
        if (!newSource.equals(loggedSource)) {
            loggedSource = newSource;
            Log.i(TAG, "USB temperature source=" + newSource + " value=" + value);
        }
    }

    private static float readUsbSysfs() {
        float best = Float.NaN;

        // power_supply temp is in tenths of a degree Celsius.
        float v = readRaw("/sys/class/power_supply/usb/temp", 10f);
        if (!Float.isNaN(v)) best = v;
        v = readRaw("/sys/class/power_supply/usb-conn/temp", 10f);
        if (!Float.isNaN(v) && (Float.isNaN(best) || v > best)) best = v;
        v = readRaw("/sys/class/power_supply/cypd3177/temp", 10f);
        if (!Float.isNaN(v) && (Float.isNaN(best) || v > best)) best = v;

        try {
            File dir = new File("/sys/class/thermal");
            File[] zones = dir.listFiles();
            if (zones != null) {
                for (File zone : zones) {
                    String name = zone.getName();
                    if (name == null || !name.startsWith("thermal_zone"))
                        continue;
                    String type;
                    try {
                        type = readLine(new File(zone, "type"));
                    } catch (Throwable ignored) {
                        continue;
                    }
                    if (type == null)
                        continue;
                    String lower = type.toLowerCase(Locale.ROOT);
                    if (!lower.equals("usb") && !lower.equals("usb-conn") &&
                            !lower.contains("usb"))
                        continue;
                    float raw = readRaw(new File(zone, "temp"), 0f);
                    if (Float.isNaN(raw))
                        continue;
                    // thermal_zone temps are millidegrees; tolerate a degree value too.
                    float scaled = raw > 200f ? raw / 1000f : raw;
                    if (scaled > -40f && scaled < 150f &&
                            (Float.isNaN(best) || scaled > best))
                        best = scaled;
                }
            }
        } catch (Throwable ignored) {
        }
        return best;
    }

    private static float readRaw(String path, float divisor) {
        return readRaw(new File(path), divisor);
    }

    private static float readRaw(File file, float divisor) {
        try {
            String line = readLine(file);
            if (line == null)
                return Float.NaN;
            float v = Float.parseFloat(line.trim());
            if (divisor > 0f)
                v /= divisor;
            if (v > -40f && v < 150f)
                return v;
        } catch (Throwable ignored) {
        }
        return Float.NaN;
    }

    private static String readLine(File file) throws Exception {
        BufferedReader reader = new BufferedReader(new FileReader(file));
        try {
            return reader.readLine();
        } finally {
            try { reader.close(); } catch (Throwable ignored) { }
        }
    }

    private static float readBatteryCelsius() {
        try {
            Context ctx = context();
            if (ctx == null)
                return Float.NaN;
            Intent battery = ctx.registerReceiver(null,
                    new IntentFilter(Intent.ACTION_BATTERY_CHANGED));
            if (battery == null)
                return Float.NaN;
            int tenths = battery.getIntExtra(BatteryManager.EXTRA_TEMPERATURE,
                    Integer.MIN_VALUE);
            if (tenths == Integer.MIN_VALUE)
                return Float.NaN;
            float celsius = tenths / 10f;
            if (celsius > -40f && celsius < 150f)
                return celsius;
        } catch (Throwable ignored) {
        }
        return Float.NaN;
    }

    private static Context context() {
        try {
            Class<?> unityPlayer = Class.forName("com.unity3d.player.UnityPlayer");
            Object activity = unityPlayer.getField("currentActivity").get(null);
            if (activity instanceof Context)
                return (Context) activity;
        } catch (Throwable ignored) {
        }
        return null;
    }
}
