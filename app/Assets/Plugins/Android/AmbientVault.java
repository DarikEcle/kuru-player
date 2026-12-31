import android.content.Context;
import android.content.Intent;
import android.net.Uri;
import android.os.Build;
import android.os.Environment;
import android.provider.Settings;

import java.io.File;
import java.io.FileInputStream;
import java.io.FileOutputStream;
import java.io.InputStream;
import java.io.RandomAccessFile;
import java.nio.charset.StandardCharsets;
import java.security.SecureRandom;
import java.util.ArrayList;
import java.util.HashMap;
import java.util.List;
import java.util.Map;

import javax.crypto.Cipher;
import javax.crypto.Mac;
import javax.crypto.SecretKeyFactory;
import javax.crypto.spec.IvParameterSpec;
import javax.crypto.spec.PBEKeySpec;
import javax.crypto.spec.SecretKeySpec;

/**
 * Optional file vault for the player.
 *
 * A 4-digit numeric code is turned into a 256-bit AES key with PBKDF2.
 * Files are rewritten as {@code <random>.a180}:
 *
 *   magic[6] | verifier[8] | iv[16] | length[8] | nameLen[2] | encName | payload
 *
 * The payload uses AES/CTR (hardware accelerated on the Quest, no padding,
 * so a 50 GB film streams in one pass). The original name is encrypted with
 * AES/CBC under the same key and a derived IV, so the file system itself
 * never shows what a vault file was.
 *
 * All payload work happens on a low-priority worker thread and reports
 * progress through a volatile field that C# polls. Four digits are a
 * convenience lock, not a security boundary, and the UI says so.
 */
public final class AmbientVault {
    private static final char FIELD = '\u001f';
    private static final char RECORD = '\u001e';
    private static final String EXT = ".a180";
    private static final String EXT_HEADER = ".a180h";
    private static final String EXT_HEADER_META = ".a180name";

    private static final byte[] MAGIC = { 'A', '1', '8', '0', 'V', '1' };
    private static final byte[] MAGIC_HEADER = { 'A', '1', '8', '0', 'V', '2' };
    // Header Obfuscation encrypts only this prefix; Full Encryption uses V1.
    private static final int PARTIAL_BYTES = 1 << 20;
    private static final byte[] SALT = {
            0x41, 0x6d, 0x62, 0x69, 0x65, 0x6e, 0x74, 0x31,
            0x38, 0x30, 0x2d, 0x76, 0x61, 0x75, 0x6c, 0x74
    };

    private static final int ITERATIONS = 4096;
    private static final int HEADER_MIN = 40;
    private static final int MAX_NAME = 2048;
    private static final int CHUNK = 4 << 20;

    private static final Map<String, SecretKeySpec> KEYS = new HashMap<String, SecretKeySpec>();
    private static final List<String> SESSION_CODES = new ArrayList<String>();

    private static volatile String jobState = "idle";
    private static volatile float jobProgress;
    private static volatile String jobMessage = "";
    private static volatile boolean cancelRequested;
    private static volatile Thread worker;

    private AmbientVault() {
    }

    // ------------------------------------------------------------------
    // Job state (polled from Unity)
    // ------------------------------------------------------------------

    /** state|progress|message ; state is idle/running/done/error. */
    public static String jobStatus() {
        return jobState + FIELD + jobProgress + FIELD + jobMessage;
    }

    public static boolean isRunning() {
        return "running".equals(jobState);
    }

    public static void cancelJob() {
        cancelRequested = true;
    }

    private static void begin(String message) {
        jobState = "running";
        jobProgress = 0f;
        jobMessage = message;
        cancelRequested = false;
    }

    private static void finish(String state, String message) {
        jobState = state;
        jobProgress = "done".equals(state) ? 1f : jobProgress;
        jobMessage = message == null ? "" : message;
    }

    // ------------------------------------------------------------------
    // Storage access
    // ------------------------------------------------------------------

    public static boolean hasAllFilesAccess() {
        if (Build.VERSION.SDK_INT >= 30) {
            try {
                return Environment.isExternalStorageManager();
            } catch (Throwable t) {
                return false;
            }
        }
        return true;
    }

    /**
     * Quest has the standard "All files access" screen. Some builds route the
     * per-app action to a generic list, so fall back to that intent.
     */
    public static boolean requestAllFilesAccess() {
        Context context = context();

        if (context == null)
            return false;

        try {
            if (Build.VERSION.SDK_INT >= 30 && Environment.isExternalStorageManager())
                return true;

            Intent intent;

            if (Build.VERSION.SDK_INT >= 30) {
                intent = new Intent(Settings.ACTION_MANAGE_APP_ALL_FILES_ACCESS_PERMISSION,
                        Uri.parse("package:" + context.getPackageName()));
            } else {
                intent = new Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS,
                        Uri.parse("package:" + context.getPackageName()));
            }

            intent.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK);
            context.startActivity(intent);
            return true;
        } catch (Throwable first) {
            try {
                Intent fallback = new Intent(Settings.ACTION_MANAGE_ALL_FILES_ACCESS_PERMISSION);
                fallback.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK);
                context.startActivity(fallback);
                return true;
            } catch (Throwable second) {
                return false;
            }
        }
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

    // ------------------------------------------------------------------
    // Folder scan
    // ------------------------------------------------------------------

    /**
     * Lists vault files in a folder. Each record is
     * path|verifierHex|decryptedName|size ; the name is empty unless one of
     * the supplied codes matches the file's verifier.
     */
    public static String scanWithNames(String dir, String codesCsv) {
        StringBuilder out = new StringBuilder();

        try {
            File folder = new File(dir);
            File[] files = folder.listFiles();

            if (files == null)
                return "";

            String[] codes = codesCsv == null || codesCsv.length() == 0
                    ? new String[0]
                    : codesCsv.split(",");

            SecretKeySpec[] keys = new SecretKeySpec[codes.length];
            byte[][] verifiers = new byte[codes.length][];

            for (int i = 0; i < codes.length; i++) {
                keys[i] = keyFor(codes[i]);
                verifiers[i] = verifierFor(keys[i]);
            }

            for (File file : files) {
                if (!file.isFile() ||
                        (!file.getName().endsWith(EXT) && !file.getName().endsWith(EXT_HEADER)))
                    continue;

                Header header = readHeader(file);

                if (header == null)
                    continue;

                int match = -1;

                for (int i = 0; i < verifiers.length; i++) {
                    if (same(header.verifier, verifiers[i])) {
                        match = i;
                        break;
                    }
                }

                String name = "";

                if (match >= 0) {
                    try {
                        byte[] plain = nameCipher(Cipher.DECRYPT_MODE, keys[match],
                                header.iv, header.encName);
                        name = new String(plain, StandardCharsets.UTF_8);
                    } catch (Throwable ignored) {
                        name = "";
                    }
                }

                out.append(file.getAbsolutePath()).append(FIELD)
                        .append(hex(header.verifier)).append(FIELD)
                        .append(name.replace(FIELD, ' ').replace(RECORD, ' ')).append(FIELD)
                        .append(file.length()).append(RECORD);
            }
        } catch (Throwable t) {
            return "";
        }

        return out.toString();
    }

    /** Session codes supplied by VaultSession; wrong trial keys in KEYS don't count. */
    public static synchronized void setSessionCodesCsv(String codesCsv) {
        SESSION_CODES.clear();

        if (codesCsv == null || codesCsv.length() == 0)
            return;

        String[] codes = codesCsv.split(",");

        for (String code : codes) {
            if (code == null || code.length() != 4)
                continue;

            boolean digits = true;
            for (int i = 0; i < code.length(); i++) {
                char c = code.charAt(i);
                if (c < '0' || c > '9') { digits = false; break; }
            }

            if (digits && !SESSION_CODES.contains(code))
                SESSION_CODES.add(code);
        }
    }

    /** Session codes already derived for scanning; provider reads no code in its URL. */
    public static synchronized String sessionCodesCsv() {
        StringBuilder out = new StringBuilder();

        for (String code : SESSION_CODES) {
            if (out.length() > 0)
                out.append(',');
            out.append(code);
        }

        return out.toString();
    }


    /**
     * Number of plaintext bytes in a vault payload, or -1 for an invalid file.
     */
    public static long vaultContentLength(File src) {
        if (src == null || !src.isFile())
            return -1;

        try {
            if (src.getName().endsWith(EXT_HEADER))
                return src.length();

            if (!src.getName().endsWith(EXT))
                return -1;

            Header header = readHeader(src);

            if (header == null)
                return -1;

            long headerSize = HEADER_MIN + header.encName.length;
            return Math.max(0, src.length() - headerSize);
        } catch (Throwable t) {
            return -1;
        }
    }

    /**
     * Streams only one output range. No temporary or full-size output is made.
     */
    public static InputStream openVaultRange(File src, String code, long offset, long maxLength)
            throws Exception {
        if (src == null || !src.isFile())
            throw new Exception("Vault file is missing");

        if (offset < 0 || maxLength < 0)
            throw new Exception("Invalid vault range");

        if (maxLength == 0)
            return new java.io.ByteArrayInputStream(new byte[0]);

        SecretKeySpec key = keyFor(code);

        if (src.getName().endsWith(EXT_HEADER))
            return openHeaderRange(src, key, offset, maxLength);

        if (src.getName().endsWith(EXT))
            return openFullRange(src, key, offset, maxLength);

        throw new Exception("Not a vault file");
    }

    /** Register a seekable loopback HTTP stream without putting the code in a URL. */
    public static String streamUrl(String path, String code) throws Exception {
        return AmbientVaultStream.url(path, code);
    }

    /** Random access into a header-obfuscated file. */
    private static InputStream openHeaderRange(File src, SecretKeySpec key, long offset, long maxLength)
            throws Exception {
        Header header = readHeader(src);

        if (header == null || !src.getName().endsWith(EXT_HEADER))
            throw new Exception("Not a header-obfuscated vault file");

        if (!same(header.verifier, verifierFor(key)))
            throw new Exception("Wrong code for this file");

        long total = src.length();
        long safeOffset = Math.min(offset, total);
        long prefixLength = Math.min(total, (long) PARTIAL_BYTES);

        if (safeOffset >= total || maxLength == 0)
            return new java.io.ByteArrayInputStream(new byte[0]);

        java.io.ByteArrayInputStream prefix = null;

        if (safeOffset < prefixLength) {
            int encryptedLength = (int) prefixLength;
            byte[] encryptedPrefix = new byte[encryptedLength];

            FileInputStream in = new FileInputStream(src);

            try {
                readFully(in, encryptedPrefix, encryptedLength);
            } finally {
                in.close();
            }

            Cipher cipher = Cipher.getInstance("AES/CTR/NoPadding");
            cipher.init(Cipher.DECRYPT_MODE, key, new IvParameterSpec(header.iv));
            byte[] plainPrefix = cipher.doFinal(encryptedPrefix);
            int prefixOffset = (int) safeOffset;
            prefix = new java.io.ByteArrayInputStream(
                    plainPrefix, prefixOffset, plainPrefix.length - prefixOffset);
        }

        FileInputStream tail = new FileInputStream(src);

        try {
            long filePosition = safeOffset < prefixLength ? prefixLength : safeOffset;
            skipFully(tail, filePosition);

            InputStream chained = prefix == null ? tail : new java.io.SequenceInputStream(prefix, tail);
            return new LimitedInputStream(chained, maxLength);
        } catch (Throwable t) {
            try { tail.close(); } catch (Throwable ignored) { }
            throw t;
        }
    }

    /** Random access into a fully encrypted AES-CTR payload. */
    private static InputStream openFullRange(File src, SecretKeySpec key, long offset, long maxLength)
            throws Exception {
        Header header = readHeader(src);

        if (header == null || !src.getName().endsWith(EXT))
            throw new Exception("Not a fully encrypted vault file");

        if (!same(header.verifier, verifierFor(key)))
            throw new Exception("Wrong code for this file");

        long headerSize = HEADER_MIN + header.encName.length;
        long total = Math.max(0, src.length() - headerSize);
        long safeOffset = Math.min(offset, total);

        if (safeOffset >= total || maxLength == 0)
            return new java.io.ByteArrayInputStream(new byte[0]);

        FileInputStream in = new FileInputStream(src);

        try {
            skipFully(in, headerSize + safeOffset);
            return new CtrRangeInputStream(in, key, header.iv, safeOffset, maxLength);
        } catch (Throwable t) {
            try { in.close(); } catch (Throwable ignored) { }
            throw t;
        }
    }

    private static void readFully(FileInputStream in, byte[] target, int length) throws Exception {
        int read = 0;

        while (read < length) {
            int count = in.read(target, read, length - read);
            if (count < 0)
                throw new Exception("Encrypted file is truncated");
            read += count;
        }
    }

    private static void skipFully(FileInputStream in, long bytes) throws Exception {
        long remaining = Math.max(0, bytes);

        while (remaining > 0) {
            long skipped = in.skip(remaining);

            if (skipped <= 0) {
                if (in.read() < 0)
                    throw new Exception("Encrypted file is truncated");
                skipped = 1;
            }

            remaining -= skipped;
        }
    }

    /** Bounded output wrapper; the caller never sees bytes past this range. */
    private static final class LimitedInputStream extends java.io.FilterInputStream {
        private long remaining;

        LimitedInputStream(InputStream in, long remaining) {
            super(in);
            this.remaining = Math.max(0, remaining);
        }

        @Override
        public int read() throws java.io.IOException {
            if (remaining == 0)
                return -1;

            int value = super.read();

            if (value >= 0)
                remaining--;

            return value;
        }

        @Override
        public int read(byte[] b, int off, int len) throws java.io.IOException {
            if (remaining == 0)
                return -1;

            int wanted = (int) Math.min(len, remaining);
            int count = super.read(b, off, wanted);

            if (count > 0)
                remaining -= count;

            return count;
        }

        @Override
        public int available() throws java.io.IOException {
            return (int) Math.min(super.available(), remaining);
        }

        @Override
        public void close() throws java.io.IOException {
            super.close();
        }
    }

    /** Random-access AES-CTR input, restricted to {@code remaining} bytes. */
    private static final class CtrRangeInputStream extends InputStream {
        private final FileInputStream in;
        private final Cipher ecb;
        private final byte[] counter;
        private final byte[] keystream = new byte[16];
        private final byte[] encryptedBlock = new byte[16];
        private int keystreamPosition;
        private boolean keystreamValid;
        private long remaining;

        CtrRangeInputStream(FileInputStream in, SecretKeySpec key, byte[] iv,
                            long outputOffset, long remaining) throws Exception {
            this.in = in;
            this.ecb = Cipher.getInstance("AES/ECB/NoPadding");
            this.ecb.init(Cipher.ENCRYPT_MODE, key);
            this.counter = counterAt(iv, outputOffset / 16);
            this.keystreamPosition = (int) (outputOffset % 16);
            this.remaining = Math.max(0, remaining);
        }

        @Override
        public int read() throws java.io.IOException {
            byte[] one = new byte[1];
            int count = read(one, 0, 1);
            return count < 0 ? -1 : one[0] & 0xff;
        }

        @Override
        public int read(byte[] b, int off, int len) throws java.io.IOException {
            if (b == null)
                throw new NullPointerException();

            if (off < 0 || len < 0 || off + len > b.length)
                throw new IndexOutOfBoundsException();

            if (len == 0)
                return 0;

            if (remaining == 0)
                return -1;

            int wantedTotal = (int) Math.min(len, remaining);
            int produced = 0;

            try {
                while (produced < wantedTotal) {
                    if (keystreamPosition == 16) {
                        incrementCounter(counter);
                        keystreamValid = false;
                        keystreamPosition = 0;
                    }

                    if (!keystreamValid) {
                        byte[] generated = ecb.doFinal(counter);
                        System.arraycopy(generated, 0, keystream, 0, 16);
                        keystreamValid = true;
                    }

                    int wanted = Math.min(wantedTotal - produced, 16 - keystreamPosition);
                    int got = in.read(encryptedBlock, 0, wanted);

                    if (got < 0)
                        break;

                    if (got == 0)
                        continue;

                    for (int i = 0; i < got; i++)
                        b[off + produced + i] = (byte) (encryptedBlock[i] ^ keystream[keystreamPosition + i]);

                    keystreamPosition += got;
                    produced += got;
                    remaining -= got;
                }
            } catch (Exception e) {
                throw new java.io.IOException(e);
            }

            return produced == 0 ? -1 : produced;
        }

        @Override
        public void close() throws java.io.IOException {
            in.close();
        }
    }

    /** Big-endian CTR initial value advanced by whole 16-byte blocks. */
    private static byte[] counterAt(byte[] iv, long blockIndex) {
        byte[] source = new byte[16];
        byte[] result = new byte[16];

        if (iv != null)
            System.arraycopy(iv, 0, source, 0, Math.min(16, iv.length));

        try {
            java.math.BigInteger value = new java.math.BigInteger(1, source)
                    .add(java.math.BigInteger.valueOf(Math.max(0, blockIndex)));
            byte[] encoded = value.toByteArray();
            int from = Math.max(0, encoded.length - 16);
            int count = Math.min(16, encoded.length - from);
            int to = 16 - count;
            System.arraycopy(encoded, from, result, to, count);
        } catch (Throwable t) {
            return source;
        }

        return result;
    }

    private static void incrementCounter(byte[] counter) {
        for (int i = 15; i >= 0; i--) {
            int value = (counter[i] & 0xff) + 1;
            counter[i] = (byte) value;

            if (value < 256)
                return;
        }
    }

    /**
     * Streams a vault payload without copying it to disk.
     *
     * <ul>
     *   <li>.a180h: only the encrypted prefix is decrypted in memory and
     *       prepended to the original file stream.</li>
     *   <li>.a180 (full encryption): the payload is decrypted on the fly from
     *       byte zero; AES-CTR is sequential, so a forward pipe is enough for
     *       playback. Nothing is written anywhere.</li>
     * </ul>
     */
    public static InputStream openVaultStream(File src, String code) throws Exception {
        Header header = readHeader(src);

        if (src == null || header == null)
            throw new Exception("Not a vault file");

        SecretKeySpec key = keyFor(code);

        if (!same(header.verifier, verifierFor(key)))
            throw new Exception("Wrong code for this file");

        if (src.getName().endsWith(EXT_HEADER))
            return openHeaderStream(src, header, key);

        long headerSize = HEADER_MIN + header.encName.length;
        FileInputStream in = new FileInputStream(src);

        try {
            long remaining = headerSize;

            while (remaining > 0) {
                long skipped = in.skip(remaining);

                if (skipped <= 0)
                    throw new Exception("Vault header is truncated");

                remaining -= skipped;
            }

            Cipher cipher = Cipher.getInstance("AES/CTR/NoPadding");
            cipher.init(Cipher.DECRYPT_MODE, key, new IvParameterSpec(header.iv));
            return new javax.crypto.CipherInputStream(in, cipher);
        } catch (Throwable t) {
            try { in.close(); } catch (Throwable ignored) { }
            throw t;
        }
    }

    /**
     * Streams a .a180h payload with only its encrypted prefix replaced.
     * Exactly PARTIAL_BYTES are read into RAM; the remainder is read from the
     * original file on demand. Nothing is copied to disk.
     */
    public static InputStream openDecryptedStream(File src, String code) throws Exception {
        return openVaultStream(src, code);
    }

    private static InputStream openHeaderStream(File src, Header header, SecretKeySpec key)
            throws Exception {
        long total = src.length();
        int encryptedLength = (int) Math.min(header.length, PARTIAL_BYTES);
        int prefixLength = (int) Math.min(total, encryptedLength);
        byte[] encryptedPrefix = new byte[prefixLength];

        FileInputStream in = new FileInputStream(src);

        try {
            int read = 0;
            while (read < prefixLength) {
                int count = in.read(encryptedPrefix, read, prefixLength - read);
                if (count < 0)
                    throw new Exception("Encrypted file is truncated");
                read += count;
            }

            byte[] plainPrefix;
            if (prefixLength > 0) {
                Cipher cipher = Cipher.getInstance("AES/CTR/NoPadding");
                cipher.init(Cipher.DECRYPT_MODE, key, new IvParameterSpec(header.iv));
                plainPrefix = cipher.doFinal(encryptedPrefix);
            } else {
                plainPrefix = new byte[0];
            }

            java.io.ByteArrayInputStream prefix = new java.io.ByteArrayInputStream(plainPrefix);
            return new java.io.SequenceInputStream(prefix, in);
        } catch (Throwable t) {
            try { in.close(); } catch (Throwable ignored) { }
            throw t;
        }
    }

    /** Reads only the 8-byte verifier; used to spot vault files cheaply. */
    public static String verifierOf(String path) {
        Header header = readHeader(new File(path));
        return header == null ? "" : hex(header.verifier);
    }

    /**
     * Which of the session codes opens this file. Empty when none of them do,
     * which is what keeps a file locked after the app restarts.
     */
    public static String codeForPath(String path, String codesCsv) {
        try {
            Header header = readHeader(new File(path));

            if (header == null)
                return "";

            String[] codes = codesCsv == null || codesCsv.length() == 0
                    ? new String[0]
                    : codesCsv.split(",");

            for (String code : codes) {
                if (same(header.verifier, verifierFor(keyFor(code))))
                    return code;
            }
        } catch (Throwable ignored) {
        }

        return "";
    }

    // ------------------------------------------------------------------
    // Encrypt
    // ------------------------------------------------------------------

    public static String startEncrypt(final String path, final String destDir, final String code,
                                      final boolean fullEncryption) {
        if ("running".equals(jobState))
            return "busy";

        if (code == null || code.length() != 4)
            return "bad-code";

        final File src = new File(path);
        final File dest = new File(destDir);

        if (!src.isFile())
            return "missing";

        if (!dest.isDirectory())
            return "missing-dest";

        begin("Encrypting");

        Thread thread = new Thread(new Runnable() {
            @Override
            public void run() {
                encryptJob(src, dest, code, fullEncryption);
            }
        }, "AmbientVaultEncrypt");

        thread.setPriority(Thread.MIN_PRIORITY);
        worker = thread;
        thread.start();

        return "started";
    }

    private static void encryptJob(File src, File dest, String code, boolean fullEncryption) {
        if (fullEncryption)
            encryptFullJob(src, dest, code);
        else
            encryptHeaderFastJob(src, dest, code);
    }

    private static File metadataFor(File output) {
        String name = output.getName();

        if (name.endsWith(EXT_HEADER))
            name = name.substring(0, name.length() - EXT_HEADER.length());

        File parent = output.getParentFile();
        File directory = parent == null ? new File(".") : parent;
        return new File(directory, name + EXT_HEADER_META);
    }

    /** Full AES-CTR payload + encrypted name + encrypted random rename. */
    private static void encryptFullJob(File src, File dest, String code) {
        File partial = null;

        try {
            SecretKeySpec key = keyFor(code);
            byte[] verifier = verifierFor(key);
            byte[] iv = new byte[16];
            new SecureRandom().nextBytes(iv);

            byte[] nameBytes = src.getName().getBytes(StandardCharsets.UTF_8);

            if (nameBytes.length > MAX_NAME)
                throw new Exception("File name too long");

            byte[] encName = nameCipher(Cipher.ENCRYPT_MODE, key, iv, nameBytes);
            long total = src.length();
            long free = dest.getUsableSpace();

            if (free > 0 && free < total + CHUNK)
                throw new Exception("Not enough free space");

            partial = new File(dest, randomName(dest) + EXT + ".part");

            FileOutputStream out = new FileOutputStream(partial);

            try {
                out.write(MAGIC);
                out.write(verifier);
                out.write(iv);
                out.write(longBytes(total));
                out.write(shortBytes(encName.length));
                out.write(encName);

                Cipher cipher = Cipher.getInstance("AES/CTR/NoPadding");
                cipher.init(Cipher.ENCRYPT_MODE, key, new IvParameterSpec(iv));

                FileInputStream in = new FileInputStream(src);

                try {
                    byte[] buffer = new byte[CHUNK];
                    long done = 0;
                    int read;

                    while ((read = in.read(buffer)) > 0) {
                        if (cancelRequested)
                            throw new Exception("Cancelled");

                        byte[] chunk = cipher.update(buffer, 0, read);

                        if (chunk != null && chunk.length > 0)
                            out.write(chunk);

                        done += read;
                        jobProgress = total > 0 ? (float) ((double) done / total) : 1f;
                    }

                    byte[] tail = cipher.doFinal();

                    if (tail != null && tail.length > 0)
                        out.write(tail);
                } finally {
                    in.close();
                }
            } finally {
                out.close();
            }

            String name = partial.getName();
            File finalFile = new File(dest, name.substring(0, name.length() - ".part".length()));

            if (!partial.renameTo(finalFile))
                throw new Exception("Could not finalise the encrypted file");

            partial = null;

            // The original is removed last: a failed encrypt never loses data.
            if (src.delete()) {
                finish("done", finalFile.getAbsolutePath());
            } else {
                finish("done", finalFile.getAbsolutePath());
                jobMessage = finalFile.getAbsolutePath() + FIELD
                        + "the original could not be deleted, so both files remain";
            }
        } catch (Throwable t) {
            finish("error", String.valueOf(t.getMessage()));

            if (partial != null) {
                try {
                    partial.delete();
                } catch (Throwable ignored) {
                }
            }
        }
    }

    /**
     * Real fast header mode. On the shared-storage filesystem, rename the
     * source into place, read/write only the first PARTIAL_BYTES, leave all
     * remaining bytes untouched. Encrypted name/extension go to a tiny
     * sidecar. The slower A180V2 full-copy path remains a cross-filesystem
     * fallback, not the normal case.
     */
    private static void encryptHeaderFastJob(File src, File dest, String code) {
        boolean renamed = false;
        boolean completed = false;
        byte[] originalPrefix = null;
        File output = null;
        File metadata = null;

        try {
            SecretKeySpec key = keyFor(code);
            byte[] verifier = verifierFor(key);
            byte[] iv = new byte[16];
            new SecureRandom().nextBytes(iv);

            byte[] nameBytes = src.getName().getBytes(StandardCharsets.UTF_8);

            if (nameBytes.length > MAX_NAME)
                throw new Exception("File name too long");

            byte[] encName = nameCipher(Cipher.ENCRYPT_MODE, key, iv, nameBytes);
            long total = src.length();

            String random = randomName(dest);
            output = new File(dest, random + EXT_HEADER);

            for (int attempt = 0; attempt < 20 && output.exists(); attempt++) {
                random = randomName(dest);
                output = new File(dest, random + EXT_HEADER);
            }

            metadata = metadataFor(output);

            int prefixLength = (int) Math.min(total, PARTIAL_BYTES);
            originalPrefix = new byte[prefixLength];

            if (prefixLength > 0) {
                RandomAccessFile original = new RandomAccessFile(src, "r");
                try {
                    original.readFully(originalPrefix);
                } finally {
                    original.close();
                }
            }

            byte[] encryptedPrefix;
            if (prefixLength > 0) {
                Cipher cipher = Cipher.getInstance("AES/CTR/NoPadding");
                cipher.init(Cipher.ENCRYPT_MODE, key, new IvParameterSpec(iv));
                encryptedPrefix = cipher.doFinal(originalPrefix);
            } else {
                encryptedPrefix = new byte[0];
            }

            // Metadata is a standard A180V2 header without payload; readHeader
            // uses it for a .a180h sibling whose payload starts at byte zero.
            FileOutputStream metaOut = new FileOutputStream(metadata);
            try {
                metaOut.write(MAGIC_HEADER);
                metaOut.write(verifier);
                metaOut.write(iv);
                metaOut.write(longBytes(total));
                metaOut.write(shortBytes(encName.length));
                metaOut.write(encName);
            } finally {
                metaOut.close();
            }

            if (!src.renameTo(output)) {
                // Cross-filesystem fallback. Correctness first; only same-tree
                // renames get the constant-time large-file fast path.
                try { metadata.delete(); } catch (Throwable ignored) { }
                encryptHeaderJob(src, dest, code);
                return;
            }

            renamed = true;

            if (prefixLength > 0) {
                RandomAccessFile rw = new RandomAccessFile(output, "rw");
                try {
                    rw.seek(0);
                    rw.write(encryptedPrefix);
                } finally {
                    rw.close();
                }
            }

            jobProgress = 1f;
            completed = true;
            finish("done", output.getAbsolutePath());
        } catch (Throwable t) {
            // Never risk losing original bytes. Restore the prefix, restore
            // the original filename, and remove any partial sidecar.
            if (renamed && output != null && originalPrefix != null) {
                try {
                    RandomAccessFile restore = new RandomAccessFile(output, "rw");
                    try {
                        restore.seek(0);
                        restore.write(originalPrefix);
                    } finally {
                        restore.close();
                    }
                } catch (Throwable ignored) {
                }

                try {
                    if (!output.renameTo(src) && output.exists() && !src.exists())
                        output.renameTo(src);
                } catch (Throwable ignored) {
                }
            }

            if (metadata != null) {
                try { metadata.delete(); } catch (Throwable ignored) { }
            }

            finish("error", String.valueOf(t.getMessage()));
        } finally {
            // `completed` is intentionally read in logs/debug; failure cleanup
            // above restores the source. Successful output remains in place.
            if (!completed) {
                // no-op; cleanup happens in catch, but avoid touching a
                // successfully restored source here.
            }
        }
    }



    /**
     * Fast mode: encrypted name + encrypted first PARTIAL_BYTES; the rest is
     * byte-for-byte unchanged. Not a strong anti-hacker format, but ordinary
     * players cannot open the header and cannot see the original name/ext.
     */
    private static void encryptHeaderJob(File src, File dest, String code) {
        File partial = null;

        try {
            SecretKeySpec key = keyFor(code);
            byte[] verifier = verifierFor(key);
            byte[] iv = new byte[16];
            new SecureRandom().nextBytes(iv);

            byte[] nameBytes = src.getName().getBytes(StandardCharsets.UTF_8);

            if (nameBytes.length > MAX_NAME)
                throw new Exception("File name too long");

            byte[] encName = nameCipher(Cipher.ENCRYPT_MODE, key, iv, nameBytes);
            long total = src.length();
            long free = dest.getUsableSpace();

            if (free > 0 && free < total + CHUNK)
                throw new Exception("Not enough free space");

            partial = new File(dest, randomName(dest) + EXT + ".part");

            FileOutputStream out = new FileOutputStream(partial);

            try {
                out.write(MAGIC_HEADER);
                out.write(verifier);
                out.write(iv);
                out.write(longBytes(total));
                out.write(shortBytes(encName.length));
                out.write(encName);

                Cipher cipher = Cipher.getInstance("AES/CTR/NoPadding");
                cipher.init(Cipher.ENCRYPT_MODE, key, new IvParameterSpec(iv));

                FileInputStream in = new FileInputStream(src);

                try {
                    int prefixLength = (int) Math.min(total, PARTIAL_BYTES);
                    byte[] prefix = new byte[prefixLength];
                    int readTotal = 0;

                    while (readTotal < prefixLength) {
                        if (cancelRequested)
                            throw new Exception("Cancelled");

                        int read = in.read(prefix, readTotal, prefixLength - readTotal);

                        if (read < 0)
                            break;

                        readTotal += read;
                    }

                    if (readTotal > 0) {
                        byte[] encryptedPrefix = cipher.update(prefix, 0, readTotal);
                        byte[] tail = cipher.doFinal();

                        if (encryptedPrefix != null && encryptedPrefix.length > 0)
                            out.write(encryptedPrefix);

                        if (tail != null && tail.length > 0)
                            out.write(tail);
                    } else {
                        byte[] tail = cipher.doFinal();

                        if (tail != null && tail.length > 0)
                            out.write(tail);
                    }

                    long done = readTotal;
                    jobProgress = total > 0 ? (float) ((double) done / total) : 1f;

                    byte[] buffer = new byte[CHUNK];
                    int read;

                    while ((read = in.read(buffer)) > 0) {
                        if (cancelRequested)
                            throw new Exception("Cancelled");

                        out.write(buffer, 0, read);
                        done += read;
                        jobProgress = total > 0 ? (float) ((double) done / total) : 1f;
                    }
                } finally {
                    in.close();
                }
            } finally {
                out.close();
            }

            String name = partial.getName();
            File finalFile = new File(dest, name.substring(0, name.length() - ".part".length()));

            if (!partial.renameTo(finalFile))
                throw new Exception("Could not finalise the encrypted file");

            partial = null;

            if (src.delete()) {
                finish("done", finalFile.getAbsolutePath());
            } else {
                finish("done", finalFile.getAbsolutePath());
                jobMessage = finalFile.getAbsolutePath() + FIELD
                        + "the original could not be deleted, so both files remain";
            }
        } catch (Throwable t) {
            finish("error", String.valueOf(t.getMessage()));

            if (partial != null) {
                try {
                    partial.delete();
                } catch (Throwable ignored) {
                }
            }
        }
    }


    // ------------------------------------------------------------------

    public static String startDecrypt(final String path, final String code,
                                      final String destDir, final boolean deleteSource) {
        if ("running".equals(jobState))
            return "busy";

        if (code == null || code.length() != 4)
            return "bad-code";

        final File src = new File(path);
        final File dest = new File(destDir);

        if (!src.isFile())
            return "missing";

        if (!dest.isDirectory() && !dest.mkdirs())
            return "missing-dest";

        final SecretKeySpec key;
        final Header header;

        try {
            key = keyFor(code);
            header = readHeader(src);

            if (header == null)
                return "not-vault";

            if (!same(header.verifier, verifierFor(key)))
                return "bad-code";
        } catch (Throwable t) {
            return "error";
        }

        begin("Decrypting");

        Thread thread = new Thread(new Runnable() {
            @Override
            public void run() {
                decryptJob(src, dest, key, header, deleteSource);
            }
        }, "AmbientVaultDecrypt");

        thread.setPriority(Thread.MIN_PRIORITY);
        worker = thread;
        thread.start();

        return "started";
    }

    private static void decryptJob(File src, File dest, SecretKeySpec key,
                                   Header header, boolean deleteSource) {
        File partial = null;

        try {
            // Header Obfuscation leaves the payload in place and encrypts only
            // its prefix. Restoring it is therefore a 1 MiB rewrite, not a
            // multi-gigabyte copy: rename back to the original name, decrypt
            // the prefix in place, drop the sidecar. Large files finish at
            // once. Cross-folder / read-only destinations fall through to the
            // general copy below.
            if (deleteSource && header.partial && src.getName().endsWith(EXT_HEADER)) {
                File restored = decryptHeaderInPlace(src, dest, key, header);

                if (restored != null) {
                    finish("done", restored.getAbsolutePath());
                    return;
                }
            }

            String plainName;

            try {
                plainName = new String(nameCipher(Cipher.DECRYPT_MODE, key, header.iv,
                        header.encName), StandardCharsets.UTF_8);
            } catch (Throwable t) {
                throw new Exception("Cannot read the stored name");
            }

            if (plainName.length() == 0 || plainName.contains("/"))
                plainName = "restored.a180";

            File outFile = unique(dest, plainName);
            partial = new File(dest, outFile.getName() + ".part");

            long free = dest.getUsableSpace();

            if (free > 0 && free < header.length + CHUNK)
                throw new Exception("Not enough free space");

            long headerSize = HEADER_MIN + header.encName.length;
            long outputRemaining = header.length;
            long encryptedRemaining = header.partial
                    ? Math.min(header.length, PARTIAL_BYTES)
                    : header.length;
            long outputDone = 0;

            RandomAccessFile in = new RandomAccessFile(src, "r");
            FileOutputStream out = new FileOutputStream(partial);

            try {
                long payloadOffset = src.getName().endsWith(EXT_HEADER) ? 0L : headerSize;
                in.seek(payloadOffset);

                Cipher cipher = Cipher.getInstance("AES/CTR/NoPadding");
                cipher.init(Cipher.DECRYPT_MODE, key, new IvParameterSpec(header.iv));

                byte[] buffer = new byte[CHUNK];

                // Encrypted prefix (Full Encryption encrypts everything).
                while (encryptedRemaining > 0) {
                    if (cancelRequested)
                        throw new Exception("Cancelled");

                    int want = (int) Math.min(buffer.length, encryptedRemaining);
                    int read = in.read(buffer, 0, want);

                    if (read <= 0)
                        throw new Exception("Encrypted file is truncated");

                    byte[] chunk = cipher.update(buffer, 0, read);

                    if (chunk != null && chunk.length > 0)
                        out.write(chunk);

                    encryptedRemaining -= read;
                    outputRemaining -= read;
                    outputDone += read;
                    jobProgress = header.length > 0
                            ? (float) ((double) outputDone / header.length)
                            : 1f;
                }

                byte[] tail = cipher.doFinal();

                if (tail != null && tail.length > 0)
                    out.write(tail);

                // Header Obfuscation leaves everything after the prefix intact.
                while (outputRemaining > 0) {
                    if (cancelRequested)
                        throw new Exception("Cancelled");

                    int want = (int) Math.min(buffer.length, outputRemaining);
                    int read = in.read(buffer, 0, want);

                    if (read <= 0)
                        throw new Exception("Encrypted file is truncated");

                    out.write(buffer, 0, read);
                    outputRemaining -= read;
                    outputDone += read;
                    jobProgress = header.length > 0
                            ? (float) ((double) outputDone / header.length)
                            : 1f;
                }
            } finally {
                in.close();
                out.close();
            }

            if (!partial.renameTo(outFile))
                throw new Exception("Could not finalise the decrypted file");

            partial = null;

            if (deleteSource) {
                src.delete();

                if (src.getName().endsWith(EXT_HEADER)) {
                    try { metadataFor(src).delete(); } catch (Throwable ignored) { }
                }
            }

            finish("done", outFile.getAbsolutePath());
        } catch (Throwable t) {
            finish("error", String.valueOf(t.getMessage()));

            if (partial != null) {
                try {
                    partial.delete();
                } catch (Throwable ignored) {
                }
            }
        }
    }


    // ------------------------------------------------------------------

    /**
     * Restores a .a180h in place: the file is renamed to its real name, only
     * the encrypted prefix is rewritten, and the sidecar is removed. Returns
     * null when the destination is another filesystem/folder or the rename is
     * refused, so the caller can fall back to a full copy.
     */
    private static File decryptHeaderInPlace(File src, File dest, SecretKeySpec key,
                                             Header header) {
        File renamedTo = null;

        try {
            File sourceDir = src.getParentFile();
            File targetDir = dest;

            if (sourceDir == null || targetDir == null)
                return null;

            if (!sourceDir.getCanonicalFile().equals(targetDir.getCanonicalFile()))
                return null;

            String plainName;

            try {
                plainName = new String(nameCipher(Cipher.DECRYPT_MODE, key, header.iv,
                        header.encName), StandardCharsets.UTF_8);
            } catch (Throwable t) {
                throw new Exception("Cannot read the stored name");
            }

            if (plainName.length() == 0 || plainName.contains("/"))
                plainName = "restored.a180";

            File outFile = unique(dest, plainName);

            if (!src.renameTo(outFile))
                return null;

            renamedTo = outFile;

            long size = outFile.length();
            int prefixLength = (int) Math.min(Math.min(size, header.length), PARTIAL_BYTES);
            byte[] encrypted = new byte[prefixLength];

            RandomAccessFile rw = new RandomAccessFile(outFile, "rw");

            try {
                rw.readFully(encrypted);

                byte[] plain;

                if (prefixLength > 0) {
                    Cipher cipher = Cipher.getInstance("AES/CTR/NoPadding");
                    cipher.init(Cipher.DECRYPT_MODE, key, new IvParameterSpec(header.iv));
                    plain = cipher.doFinal(encrypted);
                } else {
                    plain = new byte[0];
                }

                rw.seek(0);
                rw.write(plain);

                // The payload never grows; trimming protects against a stale
                // longer copy left by an interrupted earlier attempt.
                if (rw.length() > header.length)
                    rw.setLength(header.length);
            } finally {
                rw.close();
            }

            metadataFor(src).delete();
            return outFile;
        } catch (Throwable t) {
            if (renamedTo != null) {
                try {
                    if (!renamedTo.renameTo(src))
                        jobMessage = "could not restore the original file name: "
                                + renamedTo.getAbsolutePath();
                } catch (Throwable ignored) {
                }
            }

            return null;
        }
    }

    private static final class Header {
        byte[] verifier;
        byte[] iv;
        long length;
        byte[] encName;
        boolean partial;
    }

    private static Header readHeader(File file) {
        RandomAccessFile in = null;
        File headerFile = file;

        // .a180h keeps only encrypted payload in-place; its standard header
        // lives in a tiny sidecar. .a180h payload itself starts at byte zero.
        if (file != null && file.getName().endsWith(EXT_HEADER))
            headerFile = metadataFor(file);

        try {
            if (headerFile.length() < HEADER_MIN)
                return null;

            in = new RandomAccessFile(headerFile, "r");
            byte[] head = new byte[HEADER_MIN];
            in.readFully(head);

            boolean fullMagic = matchMagic(head, MAGIC);
            boolean headerMagic = matchMagic(head, MAGIC_HEADER);

            if (!fullMagic && !headerMagic)
                return null;

            Header header = new Header();
            header.partial = headerMagic;
            header.verifier = new byte[8];
            System.arraycopy(head, 6, header.verifier, 0, 8);

            header.iv = new byte[16];
            System.arraycopy(head, 14, header.iv, 0, 16);

            header.length = readLong(head, 30);

            int nameLen = ((head[38] & 0xff) << 8) | (head[39] & 0xff);

            if (nameLen <= 0 || nameLen > MAX_NAME || headerFile.length() < HEADER_MIN + nameLen)
                return null;

            header.encName = new byte[nameLen];
            in.readFully(header.encName);

            return header;
        } catch (Throwable t) {
            return null;
        } finally {
            try {
                if (in != null)
                    in.close();
            } catch (Throwable ignored) {
            }
        }
    }

    private static boolean matchMagic(byte[] head, byte[] magic) {
        if (head == null || magic == null || head.length < magic.length)
            return false;

        for (int i = 0; i < magic.length; i++) {
            if (head[i] != magic[i])
                return false;
        }

        return true;
    }

    // Scans run on the UI thread while a job runs on its worker, and both
    // ask for keys, so the cache has to be guarded.
    private static synchronized SecretKeySpec keyFor(String code) throws Exception {
        String cacheKey = code == null ? "" : code;

        SecretKeySpec cached = KEYS.get(cacheKey);

        if (cached != null)
            return cached;

        PBEKeySpec spec = new PBEKeySpec(cacheKey.toCharArray(), SALT, ITERATIONS, 256);
        SecretKeyFactory factory = SecretKeyFactory.getInstance("PBKDF2WithHmacSHA256");
        byte[] raw = factory.generateSecret(spec).getEncoded();
        spec.clearPassword();

        SecretKeySpec key = new SecretKeySpec(raw, "AES");
        KEYS.put(cacheKey, key);
        return key;
    }

    private static byte[] verifierFor(SecretKeySpec key) throws Exception {
        Mac mac = Mac.getInstance("HmacSHA256");
        mac.init(key);
        byte[] full = mac.doFinal(MAGIC);
        byte[] verifier = new byte[8];
        System.arraycopy(full, 0, verifier, 0, 8);
        return verifier;
    }

    /** Name IV is derived from the payload IV so only one IV is stored. */
    private static IvParameterSpec nameIv(byte[] iv) {
        byte[] copy = new byte[16];
        System.arraycopy(iv, 0, copy, 0, 16);
        copy[0] ^= 0x5a;
        return new IvParameterSpec(copy);
    }

    private static byte[] nameCipher(int mode, SecretKeySpec key, byte[] iv, byte[] data)
            throws Exception {
        Cipher cipher = Cipher.getInstance("AES/CBC/PKCS5Padding");
        cipher.init(mode, key, nameIv(iv));
        return cipher.doFinal(data);
    }

    // ------------------------------------------------------------------
    // Small utilities
    // ------------------------------------------------------------------

    private static File unique(File dir, String name) {
        File candidate = new File(dir, name);

        if (!candidate.exists())
            return candidate;

        int dot = name.lastIndexOf('.');
        String base = dot > 0 ? name.substring(0, dot) : name;
        String ext = dot > 0 ? name.substring(dot) : "";

        for (int i = 1; i < 500; i++) {
            candidate = new File(dir, base + " (" + i + ")" + ext);

            if (!candidate.exists())
                return candidate;
        }

        return candidate;
    }

    private static String randomName(File dir) {
        SecureRandom random = new SecureRandom();
        byte[] bytes = new byte[8];

        for (int attempt = 0; attempt < 20; attempt++) {
            random.nextBytes(bytes);
            String name = hex(bytes);
            File candidate = new File(dir, name + EXT);

            if (!candidate.exists())
                return name;
        }

        return Long.toHexString(System.nanoTime());
    }

    private static boolean same(byte[] a, byte[] b) {
        if (a == null || b == null || a.length != b.length)
            return false;

        int diff = 0;

        for (int i = 0; i < a.length; i++)
            diff |= a[i] ^ b[i];

        return diff == 0;
    }

    private static String hex(byte[] bytes) {
        if (bytes == null)
            return "";

        char[] digits = "0123456789abcdef".toCharArray();
        char[] out = new char[bytes.length * 2];

        for (int i = 0; i < bytes.length; i++) {
            int value = bytes[i] & 0xff;
            out[i * 2] = digits[value >>> 4];
            out[i * 2 + 1] = digits[value & 0xf];
        }

        return new String(out);
    }

    private static byte[] longBytes(long value) {
        byte[] out = new byte[8];

        for (int i = 0; i < 8; i++)
            out[i] = (byte) (value >>> (56 - i * 8));

        return out;
    }

    private static long readLong(byte[] data, int offset) {
        long value = 0;

        for (int i = 0; i < 8; i++)
            value = (value << 8) | (data[offset + i] & 0xffL);

        return value;
    }

    private static byte[] shortBytes(int value) {
        return new byte[]{ (byte) ((value >>> 8) & 0xff), (byte) (value & 0xff) };
    }
}
