import android.content.Context;
import android.content.SharedPreferences;
import android.security.keystore.KeyGenParameterSpec;
import android.security.keystore.KeyProperties;
import android.util.Base64;
import android.util.Log;

import java.nio.charset.StandardCharsets;
import java.security.KeyStore;

import javax.crypto.Cipher;
import javax.crypto.KeyGenerator;
import javax.crypto.SecretKey;
import javax.crypto.spec.GCMParameterSpec;

/**
 * Small Android Keystore vault for SSH secrets (passwords, private keys,
 * passphrases and command history).
 *
 * The AES-256-GCM key is generated inside AndroidKeyStore and never leaves
 * it. SharedPreferences only hold "iv || ciphertext || tag" blobs keyed by
 * the caller's id. When the keystore key is missing (app data restored on
 * another install, key invalidated) decryption fails closed: the caller gets
 * an empty string and has to enter the secret again. Nothing is written in
 * plaintext and there is no plaintext fallback.
 */
public final class AmbientSshVault {
    private static final String TAG = "AmbientSshVault";
    private static final String PREFS = "kuruplayer_ssh_vault";
    private static final String KEY_ALIAS = "kuruplayer_ssh_vault_aes";
    private static final String TRANSFORM = "AES/GCM/NoPadding";
    private static final int IV_BYTES = 12;
    private static final int TAG_BITS = 128;

    private AmbientSshVault() { }

    private static Context appContext() {
        try {
            Class<?> up = Class.forName("com.unity3d.player.UnityPlayer");
            Object activity = up.getField("currentActivity").get(null);
            if (activity instanceof Context)
                return ((Context) activity).getApplicationContext();
        } catch (Throwable ignored) { }
        return null;
    }

    private static SecretKey key(boolean create) throws Exception {
        KeyStore ks = KeyStore.getInstance("AndroidKeyStore");
        ks.load(null);
        if (ks.containsAlias(KEY_ALIAS)) {
            java.security.Key existing = ks.getKey(KEY_ALIAS, null);
            if (existing instanceof SecretKey) return (SecretKey) existing;
        }
        if (!create) return null;
        KeyGenerator generator = KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, "AndroidKeyStore");
        generator.init(new KeyGenParameterSpec.Builder(KEY_ALIAS,
                KeyProperties.PURPOSE_ENCRYPT | KeyProperties.PURPOSE_DECRYPT)
                .setBlockModes(KeyProperties.BLOCK_MODE_GCM)
                .setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE)
                .setKeySize(256)
                .setRandomizedEncryptionRequired(true)
                .build());
        return generator.generateKey();
    }

    /** Stores a value; null/empty removes it. False when the keystore is unavailable. */
    public static synchronized boolean put(String id, String value) {
        if (id == null || id.length() == 0) return false;
        try {
            Context ctx = appContext();
            if (ctx == null) return false;
            SharedPreferences prefs = ctx.getSharedPreferences(PREFS, Context.MODE_PRIVATE);
            if (value == null || value.length() == 0) {
                prefs.edit().remove(id).apply();
                return true;
            }
            Cipher cipher = Cipher.getInstance(TRANSFORM);
            cipher.init(Cipher.ENCRYPT_MODE, key(true));
            byte[] iv = cipher.getIV();
            byte[] ct = cipher.doFinal(value.getBytes(StandardCharsets.UTF_8));
            byte[] blob = new byte[1 + iv.length + ct.length];
            blob[0] = 1;
            System.arraycopy(iv, 0, blob, 1, iv.length);
            System.arraycopy(ct, 0, blob, 1 + iv.length, ct.length);
            String encoded = Base64.encodeToString(blob, Base64.NO_WRAP);
            // commit() so a profile saved right before the app is swiped away keeps its secret.
            return prefs.edit().putString(id, encoded).commit();
        } catch (Throwable t) {
            Log.w(TAG, "put failed: " + t.getClass().getSimpleName());
            return false;
        }
    }

    /** Returns the decrypted value, or null when absent or undecryptable. */
    public static synchronized String get(String id) {
        if (id == null || id.length() == 0) return null;
        try {
            Context ctx = appContext();
            if (ctx == null) return null;
            SharedPreferences prefs = ctx.getSharedPreferences(PREFS, Context.MODE_PRIVATE);
            String encoded = prefs.getString(id, null);
            if (encoded == null || encoded.length() == 0) return null;
            byte[] blob = Base64.decode(encoded, Base64.NO_WRAP);
            if (blob.length <= 1 + IV_BYTES) return null;
            SecretKey secret = key(false);
            if (secret == null) return null;
            byte[] iv = new byte[IV_BYTES];
            System.arraycopy(blob, 1, iv, 0, IV_BYTES);
            Cipher cipher = Cipher.getInstance(TRANSFORM);
            cipher.init(Cipher.DECRYPT_MODE, secret, new GCMParameterSpec(TAG_BITS, iv));
            byte[] plain = cipher.doFinal(blob, 1 + IV_BYTES, blob.length - 1 - IV_BYTES);
            return new String(plain, StandardCharsets.UTF_8);
        } catch (Throwable t) {
            Log.w(TAG, "get failed: " + t.getClass().getSimpleName());
            return null;
        }
    }

    public static synchronized boolean has(String id) {
        try {
            Context ctx = appContext();
            if (ctx == null) return false;
            SharedPreferences prefs = ctx.getSharedPreferences(PREFS, Context.MODE_PRIVATE);
            return prefs.contains(id);
        } catch (Throwable t) {
            return false;
        }
    }

    public static synchronized void remove(String id) {
        try {
            Context ctx = appContext();
            if (ctx == null) return;
            ctx.getSharedPreferences(PREFS, Context.MODE_PRIVATE).edit().remove(id).apply();
        } catch (Throwable ignored) { }
    }
}
