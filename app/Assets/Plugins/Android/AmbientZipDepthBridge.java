import android.os.Build;
import android.os.Handler;
import android.os.HandlerThread;
import android.os.Process;
import android.os.SystemClock;

import java.io.BufferedReader;
import java.io.File;
import java.io.FileReader;
import java.io.FileWriter;
import java.io.PrintWriter;
import java.nio.ByteBuffer;
import java.nio.ByteOrder;
import java.nio.FloatBuffer;
import java.util.HashMap;
import java.util.Map;
import java.util.concurrent.CountDownLatch;
import java.util.concurrent.atomic.AtomicReference;

import org.tensorflow.lite.DataType;
import org.tensorflow.lite.Interpreter;
import org.tensorflow.lite.Tensor;
import org.tensorflow.lite.gpu.GpuDelegate;
import org.tensorflow.lite.gpu.GpuDelegateFactory;
import org.tensorflow.lite.nnapi.NnApiDelegate;

/**
 * Minimal bridge from KuruPlayer to the ZipDepth TFLite model.
 *
 * Inference runs on ONE dedicated Java thread. The GPU delegate binds its GL
 * context to the thread it was created on, so the delegate, the interpreter
 * and every inference must share that thread. Pixel data crosses JNI as
 * byte[] / float[] only once per inference, not once per rendered frame.
 */
public final class AmbientZipDepthBridge {
    public static final int WIDTH = 512;
    public static final int HEIGHT = 288;

    private static volatile String lastError = "";

    private volatile Interpreter interpreter;
    private volatile GpuDelegate gpuDelegate;
    NnApiDelegate nnapiDelegate;
    private final HandlerThread workerThread;
    private final Handler worker;
    private ByteBuffer inBuf;
    private ByteBuffer outBuf;
    private final Map<Integer, Object> outputs = new HashMap<Integer, Object>();
    private final AtomicReference<float[]> latest = new AtomicReference<float[]>();

    private volatile boolean ready;
    private volatile boolean failed;
    private volatile boolean busy;
    private volatile String error = "";
    private volatile float inferenceMs;
    private volatile String backend = "CPU/XNNPACK";
    private volatile boolean nnapi;

    private static final int IO_FLOAT32 = 0;
    private static final int IO_UINT8 = 1;
    private static final int IO_INT8 = 2;
    private int inputKind = IO_FLOAT32;
    private int outputKind = IO_FLOAT32;
    private float inputScale = 1f;
    private int inputZero = 0;
    private float outputScale = 1f;
    private int outputZero = 0;
    private byte[] inputQuantLut;
    private float[] inputFloatLut;

    private AmbientZipDepthBridge(Interpreter interpreter, GpuDelegate delegate,
                                  HandlerThread workerThread, Handler worker) {
        this.interpreter = interpreter;
        this.gpuDelegate = delegate;
        this.workerThread = workerThread;
        this.worker = worker;
        configureBuffers();
        ready = interpreter != null;
    }

    /**
     * Allocates I/O buffers matching the interpreter tensor dtypes. The
     * float32 path is identical to previous builds; the quantized INT8/UINT8
     * path is used by the experimental NPU model.
     */
    private void configureBuffers() {
        inputKind = IO_FLOAT32;
        outputKind = IO_FLOAT32;
        inputScale = 1f;
        inputZero = 0;
        outputScale = 1f;
        outputZero = 0;
        inputQuantLut = null;
        inputFloatLut = null;
        if (interpreter == null) {
            inBuf = null;
            outBuf = null;
            return;
        }
        Tensor input = interpreter.getInputTensor(0);
        Tensor output = interpreter.getOutputTensor(0);
        if (input.numElements() != WIDTH * HEIGHT * 3 ||
                output.numElements() != WIDTH * HEIGHT) {
            throw new IllegalStateException("unexpected model I/O " +
                    input.numElements() + "/" + output.numElements());
        }

        DataType inType = input.dataType();
        if (inType == DataType.FLOAT32) {
            inputKind = IO_FLOAT32;
            inBuf = ByteBuffer.allocateDirect(input.numBytes()).order(ByteOrder.nativeOrder());
            inputFloatLut = new float[256];
            for (int i = 0; i < 256; i++)
                inputFloatLut[i] = i * (1f / 255f);
        } else if (inType == DataType.UINT8 || inType == DataType.INT8) {
            inputKind = inType == DataType.UINT8 ? IO_UINT8 : IO_INT8;
            Tensor.QuantizationParams qp = input.quantizationParams();
            inputScale = qp.getScale() > 0f ? qp.getScale() : 1f;
            inputZero = qp.getZeroPoint();
            inBuf = ByteBuffer.allocateDirect(input.numBytes()).order(ByteOrder.nativeOrder());
            inputQuantLut = new byte[256];
            int lo = inputKind == IO_UINT8 ? 0 : -128;
            int hi = inputKind == IO_UINT8 ? 255 : 127;
            for (int i = 0; i < 256; i++) {
                int q = Math.round((i * (1f / 255f)) / inputScale) + inputZero;
                if (q < lo) q = lo;
                else if (q > hi) q = hi;
                inputQuantLut[i] = (byte) q;
            }
        } else {
            throw new IllegalStateException("unsupported input dtype " + inType);
        }

        DataType outType = output.dataType();
        if (outType == DataType.FLOAT32) {
            outputKind = IO_FLOAT32;
            outBuf = ByteBuffer.allocateDirect(output.numBytes()).order(ByteOrder.nativeOrder());
        } else if (outType == DataType.UINT8 || outType == DataType.INT8) {
            outputKind = outType == DataType.UINT8 ? IO_UINT8 : IO_INT8;
            Tensor.QuantizationParams qp = output.quantizationParams();
            outputScale = qp.getScale() > 0f ? qp.getScale() : 1f;
            outputZero = qp.getZeroPoint();
            outBuf = ByteBuffer.allocateDirect(output.numBytes()).order(ByteOrder.nativeOrder());
        } else {
            throw new IllegalStateException("unsupported output dtype " + outType);
        }
    }

    /** Placeholder returned by createAsync(); fields are filled on the worker thread. */
    private AmbientZipDepthBridge(HandlerThread workerThread, Handler worker) {
        this.interpreter = null;
        this.gpuDelegate = null;
        this.workerThread = workerThread;
        this.worker = worker;
        // Buffers are allocated by createInternal() on the worker thread and
        // copied in once ready; the placeholder must not waste ~2.4 MB of
        // direct memory per startup.
        inBuf = null;
        outBuf = null;
    }

    /** Result of the synchronous part of create(). */
    private static final class InitResult {
        AmbientZipDepthBridge bridge;
        String failure;
    }

    public static AmbientZipDepthBridge create(String path, boolean wantGpu, String workDir) {
        return create(path, wantGpu, workDir, 0);
    }

    /**
     * @param preference 0 = GPU then NNAPI then CPU, 1 = NNAPI first,
     *                   2 = GPU only then CPU, 3 = CPU only.
     */
    public static AmbientZipDepthBridge create(String path, boolean wantGpu, String workDir,
                                               final int preference) {
        return create(path, wantGpu, workDir, preference, null);
    }

    public static AmbientZipDepthBridge create(String path, boolean wantGpu, String workDir,
                                               final int preference, final String gpuFallbackPath) {
        final HandlerThread thread = new HandlerThread("AmbientZipDepth");
        thread.start();
        final Handler handler = new Handler(thread.getLooper());
        final InitResult result = new InitResult();
        final CountDownLatch done = new CountDownLatch(1);

        handler.post(new Runnable() {
            @Override
            public void run() {
                try {
                    result.bridge = createInternal(path, wantGpu, workDir, preference,
                            gpuFallbackPath, null, thread, handler);
                } catch (Throwable t) {
                    result.failure = t.getMessage() == null ? t.toString() : t.getMessage();
                } finally {
                    done.countDown();
                }
            }
        });

        try {
            done.await();
        } catch (InterruptedException e) {
            Thread.currentThread().interrupt();
        }

        if (result.bridge == null && result.failure != null)
            lastError = "create: " + result.failure;
        return result.bridge;
    }

    /**
     * Non-blocking variant of create(): returns immediately and loads the
     * interpreter (GPU/NNAPI/CPU probing, delegate creation, warm-up) on the
     * dedicated worker thread. Callers poll isReady()/hasFailed() once per
     * frame; the Unity main thread must not wait on model loading, otherwise
     * startup freezes for about a second when the bridge spins up.
     */
    public static AmbientZipDepthBridge createAsync(final String path, final boolean wantGpu,
                                                    final String workDir, final int preference) {
        return createAsync(path, wantGpu, workDir, preference, null);
    }

    /**
     * Experimental overload: {@code path} is the model tried with NNAPI first
     * (e.g. the quantized zipdepth_base_npu); if NNAPI is rejected or fails,
     * the GPU/CPU fallback loads {@code gpuFallbackPath} when it is non-empty
     * (the proven fp16 model), so existing 3D modes and the GPU fallback keep
     * their known-good model.
     */
    public static AmbientZipDepthBridge createAsync(final String path, final boolean wantGpu,
                                                    final String workDir, final int preference,
                                                    final String gpuFallbackPath) {
        return createAsync(path, wantGpu, workDir, preference, gpuFallbackPath, null);
    }

    /**
     * Mode-3 overload: {@code secondaryGpuFallbackPath} is tried if the
     * primary GPU fallback model fails to compile/run (e.g. the new NPU FP16
     * export on an older GPU delegate), keeping the proven GPU model as a
     * last resort without affecting modes 0-2.
     */
    public static AmbientZipDepthBridge createAsync(final String path, final boolean wantGpu,
                                                    final String workDir, final int preference,
                                                    final String gpuFallbackPath,
                                                    final String secondaryGpuFallbackPath) {
        final HandlerThread thread = new HandlerThread("AmbientZipDepth");
        thread.start();
        final Handler handler = new Handler(thread.getLooper());
        final AmbientZipDepthBridge bridge = new AmbientZipDepthBridge(thread, handler);

        handler.post(new Runnable() {
            @Override
            public void run() {
                // Model load, delegate creation and the warm-up inference are
                // a multi-second CPU/GPU burst. Keep the worker at background
                // priority while that runs so the Unity main/render threads
                // and the XR compositor keep their frame budget; the launch
                // splash covers the wait. Steady-state inference afterwards
                // runs at normal priority as before.
                try {
                    Process.setThreadPriority(Process.THREAD_PRIORITY_BACKGROUND);
                } catch (Throwable ignore) {
                }
                try {
                    AmbientZipDepthBridge built =
                            createInternal(path, wantGpu, workDir, preference,
                                    gpuFallbackPath, secondaryGpuFallbackPath, thread, handler);
                    if (built == null) {
                        bridge.failed = true;
                        bridge.error = lastError;
                        thread.quit();
                        return;
                    }

                    bridge.interpreter = built.interpreter;
                    bridge.gpuDelegate = built.gpuDelegate;
                    bridge.nnapiDelegate = built.nnapiDelegate;
                    bridge.inBuf = built.inBuf;
                    bridge.outBuf = built.outBuf;
                    bridge.backend = built.backend;
                    bridge.nnapi = built.nnapi;
                    bridge.inputKind = built.inputKind;
                    bridge.outputKind = built.outputKind;
                    bridge.inputScale = built.inputScale;
                    bridge.inputZero = built.inputZero;
                    bridge.outputScale = built.outputScale;
                    bridge.outputZero = built.outputZero;
                    bridge.inputQuantLut = built.inputQuantLut;
                    bridge.inputFloatLut = built.inputFloatLut;
                    bridge.ready = true;
                } catch (Throwable t) {
                    String m = t.getMessage();
                    lastError = "create: " + (m == null ? t.toString() : m);
                    bridge.error = lastError;
                    bridge.failed = true;
                    thread.quit();
                } finally {
                    try {
                        Process.setThreadPriority(Process.THREAD_PRIORITY_DEFAULT);
                    } catch (Throwable ignore) {
                    }
                }
            }
        });

        return bridge;
    }

    private static final String NNAPI_CACHE_VERSION = "v2";
    private static final String NNAPI_CACHE_FILE = "zipdepth_nnapi_probe.cache";

    /**
     * Fingerprint for the NNAPI probe decision. The probe result depends on
     * the model file and the OS/NNAPI stack, so an OS update or a re-exported
     * model automatically invalidates the cached rejection.
     */
    private static String nnapiProbeKey(String path) {
        File f = new File(path);
        return NNAPI_CACHE_VERSION + "|" + Build.FINGERPRINT + "|"
                + Build.VERSION.SDK_INT + "|" + Build.BOARD + "|"
                + Build.DEVICE + "|" + Build.MODEL + "|"
                + f.length() + "|" + f.lastModified();
    }

    private static String readNnapiCache(String workDir, String key) {
        if (workDir == null || workDir.isEmpty() || key == null)
            return null;
        File f = new File(workDir, NNAPI_CACHE_FILE);
        if (!f.isFile())
            return null;
        try (BufferedReader r = new BufferedReader(new FileReader(f))) {
            String version = r.readLine();
            String savedKey = r.readLine();
            String reason = r.readLine();
            if (NNAPI_CACHE_VERSION.equals(version) && key.equals(savedKey))
                return reason == null || reason.isEmpty() ? "rejected" : reason;
        } catch (Throwable ignore) {
        }
        return null;
    }

    private static void writeNnapiCache(String workDir, String key, String reason) {
        if (workDir == null || workDir.isEmpty() || key == null)
            return;
        try {
            File dir = new File(workDir);
            if (!dir.exists())
                dir.mkdirs();
            File f = new File(dir, NNAPI_CACHE_FILE);
            String safeReason = reason == null ? "rejected"
                    : reason.replace('\n', ' ').replace('\r', ' ');
            try (PrintWriter w = new PrintWriter(new FileWriter(f, false))) {
                w.println(NNAPI_CACHE_VERSION);
                w.println(key);
                w.println(safeReason);
            }
        } catch (Throwable ignore) {
        }
    }

    private static void clearNnapiCache(String workDir) {
        if (workDir == null || workDir.isEmpty())
            return;
        try {
            new File(workDir, NNAPI_CACHE_FILE).delete();
        } catch (Throwable ignore) {
        }
    }

    /** Runs on the dedicated worker thread. */
    private static AmbientZipDepthBridge createInternal(String path, boolean wantGpu,
                                                        String workDir, int preference,
                                                        String gpuFallbackPath,
                                                        String secondaryGpuFallbackPath,
                                                        HandlerThread thread, Handler handler) {
        String gpuNotes = "";
        boolean tryGpuFirst = wantGpu && preference != 1 && preference != 3;
        final String gpuPath = gpuFallbackPath != null && !gpuFallbackPath.isEmpty()
                ? gpuFallbackPath : path;
        final String nnapiCacheKey = preference == 1 ? nnapiProbeKey(path) : null;

        if (tryGpuFirst) {
            AmbientZipDepthBridge gpu = tryGpuStack(gpuPath, workDir, thread, handler);
            if (gpu == null && secondaryGpuFallbackPath != null &&
                    !secondaryGpuFallbackPath.isEmpty() &&
                    !secondaryGpuFallbackPath.equals(gpuPath)) {
                String primaryError = lastError;
                gpu = tryGpuStack(secondaryGpuFallbackPath, workDir, thread, handler);
                if (gpu != null)
                    gpuNotes = appendNote(gpuNotes, "primary GPU model failed (" +
                            primaryError + "); old GPU model active");
            }
            if (gpu != null) {
                lastError = gpuNotes.isEmpty()
                        ? gpu.backend + " active"
                        : gpuNotes + "; " + gpu.backend + " active";
                return gpu;
            }
            gpuNotes = lastError;
        }

        // NNAPI maps to a vendor accelerator when the platform exposes one.
        // Quest 3 currently has no neuralnetworks HAL, so the request silently
        // runs on CPU/XNNPACK; remember a rejected probe per OS/model and skip
        // it on later starts (experimental preference 1 only).
        if (preference != 2 && preference != 3) {
            String cachedReject = preference == 1
                    ? readNnapiCache(workDir, nnapiCacheKey) : null;
            if (preference == 1 && cachedReject != null) {
                android.util.Log.i("KuruPlayer",
                        "ZipDepth NNAPI skipped (cached rejection: " + cachedReject + ")");
                gpuNotes = appendNote(gpuNotes,
                        "NNAPI skipped (cached " + cachedReject + ")");
            } else {
            NnApiDelegate nn = null;
            Interpreter nnapi = null;
            try {
                Interpreter.Options opts = new Interpreter.Options();
                opts.setNumThreads(4);
                nn = new NnApiDelegate();
                opts.addDelegate(nn);
                nnapi = new Interpreter(new File(path), opts);
                AmbientZipDepthBridge bridge =
                        new AmbientZipDepthBridge(nnapi, null, thread, handler);
                bridge.nnapiDelegate = nn;
                bridge.nnapi = true;
                bridge.backend = "NNAPI/Hexagon";

                // The first run builds the NNAPI graph; the second is timed.
                // Experimental mode (preference 1) accepts NNAPI only when it
                // beats the proven GPU path; otherwise it falls back to GPU.
                bridge.warmup();
                long t0 = SystemClock.elapsedRealtime();
                bridge.warmup();
                long warmupMs = SystemClock.elapsedRealtime() - t0;
                if (preference == 1 && warmupMs > 50L) {
                    android.util.Log.i("KuruPlayer",
                            "ZipDepth NNAPI rejected: " + warmupMs + " ms warmup");
                    gpuNotes = appendNote(gpuNotes, "NNAPI too slow (" + warmupMs + " ms)");
                    writeNnapiCache(workDir, nnapiCacheKey, "too slow: " + warmupMs + " ms");
                    try { nnapi.close(); } catch (Throwable ignore) {}
                    try { nn.close(); } catch (Throwable ignore) {}
                    nnapi = null;
                    nn = null;
                } else {
                    if (preference == 1)
                        clearNnapiCache(workDir);
                    lastError = appendNote(gpuNotes,
                            "NNAPI/Hexagon active (" + warmupMs + " ms warmup)");
                    android.util.Log.i("KuruPlayer",
                            "ZipDepth NNAPI ready: " + warmupMs + " ms warmup");
                    return bridge;
                }
            } catch (Throwable t) {
                String m = t.getMessage();
                String msg = m == null ? t.toString() : m;
                gpuNotes = appendNote(gpuNotes, "NNAPI failed: " + msg);
                if (preference == 1)
                    writeNnapiCache(workDir, nnapiCacheKey, "failed: " + msg);
                if (nnapi != null) {
                    try { nnapi.close(); } catch (Throwable ignore) {}
                }
                if (nn != null) {
                    try { nn.close(); } catch (Throwable ignore) {}
                }
            }
            }
        }

        // The "NPU first" preference still needs a usable path if NNAPI
        // cannot compile the model.
        if (!tryGpuFirst && wantGpu && preference == 1) {
            AmbientZipDepthBridge gpu = tryGpuStack(gpuPath, workDir, thread, handler);
            if (gpu == null && secondaryGpuFallbackPath != null &&
                    !secondaryGpuFallbackPath.isEmpty() &&
                    !secondaryGpuFallbackPath.equals(gpuPath)) {
                String primaryError = lastError;
                gpu = tryGpuStack(secondaryGpuFallbackPath, workDir, thread, handler);
                if (gpu != null)
                    gpuNotes = appendNote(gpuNotes, "primary GPU model failed (" +
                            primaryError + "); old GPU model active");
            }
            if (gpu != null) {
                lastError = appendNote(gpuNotes, gpu.backend + " active");
                return gpu;
            }
            gpuNotes = appendNote(gpuNotes, lastError);
        }

        // CPU/XNNPACK fallback. Slower, but always available.
        try {
            Interpreter.Options opts = new Interpreter.Options();
            opts.setNumThreads(6);
            Interpreter cpu = new Interpreter(new File(gpuPath), opts);
            lastError = appendNote(gpuNotes, "CPU/XNNPACK active");
            AmbientZipDepthBridge bridge =
                    new AmbientZipDepthBridge(cpu, null, thread, handler);
            bridge.backend = "CPU/XNNPACK";
            return bridge;
        } catch (Throwable t) {
            String m = t.getMessage();
            lastError = appendNote(gpuNotes, "create: " + (m == null ? t.toString() : m));
            return null;
        }
    }

    /** GPU stack: OpenGL first (measured fast path on Quest 3), OpenCL second. */
    private static AmbientZipDepthBridge tryGpuStack(String path, String workDir,
                                                     HandlerThread thread, Handler handler) {
        // OpenGL is the backend that is actually used on the Quest 3. The
        // previous order probed (and preloaded vendor libraries for) OpenCL
        // first, so every cold start paid for a rejected OpenCL delegate and
        // then compiled the whole graph again for OpenGL.
        AmbientZipDepthBridge gpu =
                tryGpu(path, GpuDelegateFactory.Options.GpuBackend.OPENGL, "GPU/OpenGL", thread, handler);
        if (gpu != null)
            return gpu;

        String firstError = lastError;
        preloadSystemOpenCL(workDir);
        gpu = tryGpu(path, GpuDelegateFactory.Options.GpuBackend.OPENCL, "GPU/OpenCL", thread, handler);
        if (gpu != null)
            return gpu;

        lastError = appendNote(firstError, lastError);
        return null;
    }

    private static String appendNote(String notes, String note) {
        return notes == null || notes.isEmpty() ? note : notes + "; " + note;
    }

    /**
     * The app linker namespace cannot resolve libOpenCL.so on its own: the
     * vendor loader needs libvndksupport.so which is not in the public set.
     * Loading the vendor loader by absolute path first makes the later
     * dlopen("libOpenCL.so") reuse the already mapped library.
     */
    private static void preloadSystemOpenCL(String workDir) {
        // Driver first, then the loader: the loader dlopens the driver by
        // soname, which resolves to the already mapped copy.
        if (loadVendorOpenCL("/vendor/lib64/libOpenCL_adreno.so") &&
                loadVendorOpenCL("/vendor/lib64/libOpenCL.so")) {
            android.util.Log.i("KuruPlayer", "ZipDepth: preloaded vendor OpenCL");
            return;
        }

        if (workDir == null || workDir.isEmpty())
            return;

        try {
            String driver = copyToWorkDir(workDir, "/vendor/lib64/libOpenCL_adreno.so");
            String loader = copyToWorkDir(workDir, "/vendor/lib64/libOpenCL.so");
            if (driver != null && loader != null) {
                System.load(driver);
                System.load(loader);
                android.util.Log.i("KuruPlayer", "ZipDepth: preloaded copied OpenCL from " + workDir);
            }
        } catch (Throwable t) {
            android.util.Log.w("KuruPlayer", "ZipDepth: copied OpenCL preload failed: " + t);
        }
    }

    private static boolean loadVendorOpenCL(String path) {
        try {
            System.load(path);
            return true;
        } catch (Throwable t) {
            android.util.Log.w("KuruPlayer", "ZipDepth: cannot load " + path + ": " + t);
            return false;
        }
    }

    private static String copyToWorkDir(String workDir, String source) {
        try {
            File src = new File(source);
            if (!src.canRead())
                return null;
            File dst = new File(workDir, src.getName());
            if (!dst.exists() || dst.length() != src.length()) {
                java.io.InputStream in = new java.io.FileInputStream(src);
                java.io.OutputStream out = new java.io.FileOutputStream(dst);
                try {
                    byte[] buf = new byte[65536];
                    int n;
                    while ((n = in.read(buf)) > 0)
                        out.write(buf, 0, n);
                } finally {
                    try { in.close(); } catch (Throwable ignore) {}
                    try { out.close(); } catch (Throwable ignore) {}
                }
            }
            return dst.getAbsolutePath();
        } catch (Throwable t) {
            android.util.Log.w("KuruPlayer", "ZipDepth: cannot copy " + source + ": " + t);
            return null;
        }
    }

    /**
     * Tries one GPU backend and validates it with a real inference: the
     * delegate can be applied to the graph and still create zero kernels,
     * which only shows up when the interpreter runs.
     * Only called on the dedicated worker thread.
     */
    private static AmbientZipDepthBridge tryGpu(String path,
                                                GpuDelegateFactory.Options.GpuBackend backend,
                                                String label,
                                                HandlerThread thread, Handler handler) {
        GpuDelegate delegate = null;
        Interpreter gpu = null;
        try {
            long startedAt = System.currentTimeMillis();
            GpuDelegateFactory.Options options = new GpuDelegateFactory.Options();
            options.setForceBackend(backend);
            options.setPrecisionLossAllowed(true);
            delegate = new GpuDelegate(options);

            Interpreter.Options opts = new Interpreter.Options();
            opts.setNumThreads(2);
            opts.addDelegate(delegate);
            gpu = new Interpreter(new File(path), opts);

            AmbientZipDepthBridge bridge =
                    new AmbientZipDepthBridge(gpu, delegate, thread, handler);
            bridge.backend = label;
            bridge.warmup();
            android.util.Log.i("KuruPlayer", "ZipDepth " + label + " ready in "
                    + (System.currentTimeMillis() - startedAt) + " ms");
            return bridge;
        } catch (Throwable t) {
            String m = t.getMessage();
            String note = label + " failed: " + (m == null ? t.toString() : m);
            android.util.Log.w("KuruPlayer", "ZipDepth " + note);
            lastError = note;
            if (gpu != null) {
                try { gpu.close(); } catch (Throwable ignore) {}
            }
            if (delegate != null) {
                try { delegate.close(); } catch (Throwable ignore) {}
            }
            return null;
        }
    }

    /** Runs one zero-filled inference to prove the backend actually works. */
    private void warmup() {
        inBuf.clear();
        if (inputKind == IO_FLOAT32) {
            FloatBuffer input = inBuf.asFloatBuffer();
            for (int i = 0; i < WIDTH * HEIGHT * 3; i++)
                input.put(0.5f);
            input.rewind();
            inBuf.position(0);
        } else {
            byte q = inputQuantLut[128];
            for (int i = 0; i < inBuf.capacity(); i++)
                inBuf.put(q);
            inBuf.position(0);
        }

        outBuf.clear();
        outputs.clear();
        outputs.put(0, outBuf);
        interpreter.runForMultipleInputsOutputs(new Object[] { inBuf }, outputs);
        outBuf.position(0);
    }

    public static String lastError() {
        return lastError;
    }

    /** True once the interpreter and delegate are ready for submit(). */
    public boolean isReady() {
        return ready;
    }

    /** True when background initialization failed; lastError() has the reason. */
    public boolean hasFailed() {
        return failed;
    }

    public boolean isGpu() {
        return gpuDelegate != null;
    }

    public boolean isNnapi() {
        return nnapi;
    }

    public String backend() {
        return backend;
    }

    public boolean canAcceptFrame() {
        return ready && !busy;
    }

    /** Queues inference on the SAME thread that created the interpreter. */
    public void submit(final byte[] rgb) {
        if (rgb == null || rgb.length != WIDTH * HEIGHT * 3)
            return;
        submitData(rgb, false);
    }

    /**
     * Experimental mode 3: raw RGBA readback (bottom-up rows). The flip,
     * RGBA->RGB conversion and quantization happen here on the Java worker
     * instead of in the Unity main-thread C# loop.
     */
    public void submitRgba(final byte[] rgba, final int width, final int height) {
        if (width != WIDTH || height != HEIGHT || rgba == null ||
                rgba.length != WIDTH * HEIGHT * 4)
            return;
        submitData(rgba, true);
    }

    private void fillInputFromRgb(byte[] rgb) {
        if (inputKind == IO_FLOAT32) {
            FloatBuffer input = inBuf.asFloatBuffer();
            for (int i = 0; i < rgb.length; i++)
                input.put(inputFloatLut[rgb[i] & 0xff]);
            input.rewind();
            inBuf.position(0);
        } else {
            for (int i = 0; i < rgb.length; i++)
                inBuf.put(inputQuantLut[rgb[i] & 0xff]);
            inBuf.position(0);
        }
    }

    private void fillInputFromRgba(byte[] rgba) {
        if (inputKind == IO_FLOAT32) {
            FloatBuffer input = inBuf.asFloatBuffer();
            float[] lut = inputFloatLut;
            for (int y = 0; y < HEIGHT; y++) {
                int srcRow = (HEIGHT - 1 - y) * WIDTH * 4;
                for (int x = 0; x < WIDTH; x++) {
                    int s = srcRow + x * 4;
                    input.put(lut[rgba[s] & 0xff]);
                    input.put(lut[rgba[s + 1] & 0xff]);
                    input.put(lut[rgba[s + 2] & 0xff]);
                }
            }
            input.rewind();
            inBuf.position(0);
        } else {
            byte[] lut = inputQuantLut;
            for (int y = 0; y < HEIGHT; y++) {
                int srcRow = (HEIGHT - 1 - y) * WIDTH * 4;
                for (int x = 0; x < WIDTH; x++) {
                    int s = srcRow + x * 4;
                    inBuf.put(lut[rgba[s] & 0xff]);
                    inBuf.put(lut[rgba[s + 1] & 0xff]);
                    inBuf.put(lut[rgba[s + 2] & 0xff]);
                }
            }
            inBuf.position(0);
        }
    }

    private void submitData(final byte[] data, final boolean rgba) {
        if (!ready || busy || data == null)
            return;

        busy = true;
        worker.post(new Runnable() {
            @Override
            public void run() {
                try {
                    final Interpreter local = interpreter;
                    if (local == null)
                        return;

                    inBuf.clear();
                    if (rgba)
                        fillInputFromRgba(data);
                    else
                        fillInputFromRgb(data);

                    outBuf.clear();
                    outputs.clear();
                    outputs.put(0, outBuf);

                    long start = System.nanoTime();
                    Object[] inputs = new Object[] { inBuf };
                    local.runForMultipleInputsOutputs(inputs, outputs);
                    inferenceMs = (float) ((System.nanoTime() - start) / 1_000_000.0);

                    outBuf.position(0);
                    float[] flat = new float[WIDTH * HEIGHT];
                    if (outputKind == IO_FLOAT32) {
                        FloatBuffer output = outBuf.asFloatBuffer();
                        output.get(flat);
                    } else {
                        for (int i = 0; i < flat.length; i++) {
                            int q = outputKind == IO_UINT8 ? (outBuf.get(i) & 0xff) : outBuf.get(i);
                            flat[i] = (q - outputZero) * outputScale;
                        }
                    }
                    latest.set(flat);
                } catch (Throwable t) {
                    String m = t.getMessage();
                    error = "inference: " + (m == null ? t.toString() : m);
                } finally {
                    busy = false;
                }
            }
        });
    }

    /** Returns the newest depth map (512x288 float, row-major) once. */
    public float[] takeLatest() {
        return latest.getAndSet(null);
    }

    public String getError() {
        return error;
    }

    public float getInferenceMs() {
        return inferenceMs;
    }

    public int getState() {
        return interpreter == null ? 2 : (busy ? 0 : 1);
    }

    public void close() {
        worker.post(new Runnable() {
            @Override
            public void run() {
                final Interpreter local = interpreter;
                final GpuDelegate gpu = gpuDelegate;
                final NnApiDelegate nn = nnapiDelegate;
                if (local != null) {
                    try { local.close(); } catch (Throwable t) {}
                }
                if (gpu != null) {
                    try { gpu.close(); } catch (Throwable t) {}
                }
                if (nn != null) {
                    try { nn.close(); } catch (Throwable t) {}
                }
                ready = false;
                busy = false;
                workerThread.quit();
            }
        });
    }
}
