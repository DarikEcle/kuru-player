package com.unity3d.player;

import android.content.ContentProvider;
import android.content.ContentValues;
import android.database.Cursor;
import android.net.Uri;
import android.os.ParcelFileDescriptor;

import java.io.File;
import java.io.FileNotFoundException;
import java.io.FileOutputStream;
import java.io.InputStream;

/** Streaming, no-temporary-copy provider for KuruPlayer .a180h files. */
public final class AmbientVaultProvider extends ContentProvider {
    private static final String AUTHORITY = "com.kuruplayer.player.vault";

    public static String headerUri(String sourcePath) {
        return "content://" + AUTHORITY + "/header?source=" + Uri.encode(sourcePath);
    }

    @Override
    public boolean onCreate() {
        return true;
    }

    @Override
    public ParcelFileDescriptor openFile(Uri uri, String mode) throws FileNotFoundException {
        String source = uri.getQueryParameter("source");

        if (source == null || source.length() == 0)
            throw new FileNotFoundException("Missing source");

        File file = new File(source);

        if (!file.isFile())
            throw new FileNotFoundException("Source not found");

        String codes;
        String code;

        try {
            codes = (String) callVault("sessionCodesCsv", new Class<?>[0], new Object[0]);
            code = (String) callVault("codeForPath", new Class<?>[]{ String.class, String.class },
                    new Object[]{ source, codes });
        } catch (Throwable t) {
            FileNotFoundException error = new FileNotFoundException(String.valueOf(t.getMessage()));
            error.initCause(t);
            throw error;
        }

        if (code == null || code.length() == 0) {
            android.util.Log.w("AmbientVault", "openFile: no session code for " + source);
            throw new FileNotFoundException("No session code opens this file");
        }

        final InputStream input;

        try {
            input = (InputStream) callVault("openVaultStream", new Class<?>[]{ File.class, String.class },
                    new Object[]{ file, code });
        } catch (Throwable t) {
            android.util.Log.w("AmbientVault", "openFile: cannot stream " + source + ": " + t);
            FileNotFoundException error = new FileNotFoundException(String.valueOf(t.getMessage()));
            error.initCause(t);
            throw error;
        }

        final ParcelFileDescriptor[] pipe;

        try {
            pipe = ParcelFileDescriptor.createPipe();
        } catch (Throwable t) {
            try { input.close(); } catch (Throwable ignored) { }
            FileNotFoundException error = new FileNotFoundException("Cannot create stream pipe");
            error.initCause(t);
            throw error;
        }

        Thread worker = new Thread(new Runnable() {
            @Override
            public void run() {
                FileOutputStream output = new ParcelFileDescriptor.AutoCloseOutputStream(pipe[1]);

                try {
                    byte[] buffer = new byte[1 << 20];
                    int read;

                    while ((read = input.read(buffer)) > 0)
                        output.write(buffer, 0, read);
                } catch (Throwable ignored) {
                    // Reader closed early / seek / playback stopped: cancel.
                } finally {
                    try { input.close(); } catch (Throwable ignored) { }
                    try { output.close(); } catch (Throwable ignored) { }
                }
            }
        }, "AmbientVaultStream");

        worker.setPriority(Thread.MIN_PRIORITY);
        worker.start();

        return pipe[0];
    }

    private static Object callVault(String name, Class<?>[] parameterTypes, Object[] arguments) throws Exception {
        Class<?> vault = Class.forName("AmbientVault");

        try {
            return vault.getMethod(name, parameterTypes).invoke(null, arguments);
        } catch (java.lang.reflect.InvocationTargetException t) {
            Throwable cause = t.getCause();

            if (cause instanceof Exception)
                throw (Exception) cause;
            if (cause instanceof Error)
                throw (Error) cause;

            throw t;
        }
    }

    @Override
    public Cursor query(Uri uri, String[] projection, String selection, String[] selectionArgs,
                        String sortOrder) {
        return null;
    }

    @Override
    public String getType(Uri uri) {
        return null;
    }

    @Override
    public Uri insert(Uri uri, ContentValues values) {
        return null;
    }

    @Override
    public int delete(Uri uri, String selection, String[] selectionArgs) {
        return 0;
    }

    @Override
    public int update(Uri uri, ContentValues values, String selection, String[] selectionArgs) {
        return 0;
    }
}
