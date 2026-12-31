package com.hierynomus.smbj.share;

import com.hierynomus.mssmb2.messages.SMB2ReadResponse;

import java.io.IOException;
import java.util.ArrayList;
import java.util.List;
import java.util.concurrent.Future;

/**
 * Pipelined SMB2 reads for KuruPlayer's SMB streaming.
 *
 * <p>SMBJ's public File.read() issues one synchronous SMB2 READ and waits for
 * its response, which caps a Wi-Fi stream at one round-trip per request
 * (~30-70 MB/s on a Quest 3). 400 Mbit/s video needs ~50 MB/s sustained, so a
 * few parallel READ requests are kept in flight and their responses copied in
 * order. Declared in SMBJ's package to reach package-private
 * File.readAsync(offset, length); the public SMB2ReadResponse.getData() gives
 * the payload.
 */
public final class AmbientSmbPipeline {
    // Some servers (e.g. impacket, Samba with small max read) answer an SMB2
    // READ with fewer bytes than requested. Multiple pipelined requests would
    // then leave gaps because later requests were issued at a larger offset.
    // Learn the server's real maximum and never pipeline past a short reply.
    private static volatile int learnedChunkSize = 0;

    private AmbientSmbPipeline() {
    }

    /**
     * Reads up to {@code length} bytes at {@code offset} into {@code dst}.
     * Issues up to {@code parallelism} requests of {@code requestSize} bytes
     * concurrently. Returns bytes copied, or -1 on end of file.
     */
    public static int read(File file, long offset, byte[] dst, int dstOff, int length,
                           int requestSize, int parallelism) throws IOException {
        if (length <= 0)
            return 0;
        int reqSize = Math.max(32768, Math.min(requestSize, 8 * 1024 * 1024));
        int learned = learnedChunkSize;
        if (learned > 0 && learned < reqSize)
            reqSize = learned;
        int par = Math.max(1, Math.min(parallelism, 16));
        List<Future<SMB2ReadResponse>> futures = new ArrayList<Future<SMB2ReadResponse>>(par);
        int[] sizes = new int[par];
        int total = 0;
        for (int i = 0; i < par && total < length; i++) {
            int n = Math.min(reqSize, length - total);
            sizes[i] = n;
            try {
                futures.add(file.readAsync(offset + total, n));
            } catch (Throwable t) {
                if (futures.isEmpty())
                    throw asIo(t);
                break;
            }
            total += n;
        }

        int copied = 0;
        int remaining = length;
        for (int i = 0; i < futures.size(); i++) {
            SMB2ReadResponse resp;
            try {
                resp = futures.get(i).get();
            } catch (Throwable t) {
                if (i == 0)
                    throw asIo(t);
                break;
            }
            long status = resp.getHeader().getStatusCode();
            byte[] data = resp.getData();
            if (status != 0L || data == null || data.length == 0) {
                if (i == 0 && status != 0xc0000011L) // STATUS_END_OF_FILE
                    throw new IOException("SMB2 read status 0x" + Long.toHexString(status));
                break;
            }
            int n = Math.min(Math.min(data.length, sizes[i]), remaining);
            if (n > 0) {
                System.arraycopy(data, 0, dst, dstOff + copied, n);
                copied += n;
                remaining -= n;
            }
            if (n < sizes[i]) {
                // A short read means the server's real frame is smaller than
                // requested (or the file ends here). Later pipelined requests
                // were issued at an offset further ahead, so they must not be
                // used for this contiguous copy.
                if (i == 0 && remaining > 0 && n >= 4096)
                    learnedChunkSize = n;
                for (int j = i + 1; j < futures.size(); j++) {
                    try { futures.get(j).cancel(true); } catch (Throwable ignored) {}
                }
                break;
            }
            if (remaining <= 0)
                break;
        }
        return copied > 0 ? copied : -1;
    }

    private static IOException asIo(Throwable t) {
        Throwable c = t;
        while (c.getCause() != null)
            c = c.getCause();
        return new IOException(c.getMessage() == null ? c.getClass().getSimpleName() : c.getMessage(), c);
    }
}
