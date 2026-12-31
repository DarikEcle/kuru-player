import android.content.ContentValues;
import android.content.Context;
import android.net.Uri;
import android.os.Environment;
import android.provider.MediaStore;

import java.io.FileInputStream;
import java.io.InputStream;
import java.io.IOException;
import java.io.OutputStream;

/**
 * Saves a downloaded file into the public Download folder through MediaStore,
 * so the update APK is visible in the headset's file manager without asking
 * for legacy storage permissions and without installing anything.
 */
public final class AmbientDownloads {
    private AmbientDownloads() {}

    public static String saveToDownloads(Context context, String srcPath, String displayName, String mime) {
        if (context == null) return "ERROR:no context";
        if (srcPath == null || srcPath.length() == 0) return "ERROR:no source file";
        final Context app = context.getApplicationContext();
        Uri uri = null;
        try {
            ContentValues values = new ContentValues();
            values.put(MediaStore.MediaColumns.DISPLAY_NAME, displayName);
            values.put(MediaStore.MediaColumns.MIME_TYPE, mime);
            values.put(MediaStore.MediaColumns.RELATIVE_PATH, Environment.DIRECTORY_DOWNLOADS);
            values.put(MediaStore.MediaColumns.IS_PENDING, 1);

            uri = app.getContentResolver().insert(MediaStore.Downloads.EXTERNAL_CONTENT_URI, values);
            if (uri == null) return "ERROR:MediaStore insert failed";

            try (InputStream in = new FileInputStream(srcPath);
                 OutputStream out = app.getContentResolver().openOutputStream(uri)) {
                if (out == null) throw new IOException("openOutputStream returned null");
                byte[] buffer = new byte[64 * 1024];
                int read;
                while ((read = in.read(buffer)) > 0) {
                    out.write(buffer, 0, read);
                }
                out.flush();
            }

            ContentValues done = new ContentValues();
            done.put(MediaStore.MediaColumns.IS_PENDING, 0);
            app.getContentResolver().update(uri, done, null, null);
            return "OK:" + uri.toString();
        } catch (Exception e) {
            if (uri != null) {
                try { app.getContentResolver().delete(uri, null, null); } catch (Exception ignored) {}
            }
            return "ERROR:" + e.getMessage();
        }
    }
}
