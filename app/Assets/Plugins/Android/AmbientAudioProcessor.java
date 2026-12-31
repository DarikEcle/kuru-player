import androidx.media3.common.C;
import androidx.media3.common.audio.AudioProcessor;
import androidx.media3.common.audio.BaseAudioProcessor;

import java.nio.ByteBuffer;
import java.nio.ByteOrder;
import java.nio.FloatBuffer;
import java.nio.ShortBuffer;

/**
 * PCM DSP for the ExoPlayer (AC-3 / E-AC-3) audio sidecar.
 *
 * Unity's AudioSource never sees this audio, so SpatialAudioFilter's EQ,
 * reverb and limiter cannot run. This processor applies the same three-band
 * EQ, four-comb/two-allpass reverb and soft limiter in the Media3 pipeline.
 *
 * Parameters are written by AmbientMediaBridge.setAudioDsp() from Unity and
 * read here as volatile fields on the audio thread, so a fader move never
 * needs a lock or an allocation.
 */
final class AmbientAudioProcessor extends BaseAudioProcessor {
    static volatile float lowDb;
    static volatile float midDb;
    static volatile float highDb;
    static volatile int reverbMode;
    static volatile float reverbMix;
    static volatile float reverbSub;
    static volatile float reverbBass;
    static volatile float reverbHigh;
    static volatile float limiterDb;

    // ---- audio visualizer tap -------------------------------------------
    // The visualizer reads the last 1024 mono samples of the processed mix
    // (post EQ/reverb/limiter) at ~20 Hz and runs its own FFT in C#. The
    // audio thread only writes into a lock-free power-of-two ring; reading
    // never blocks playback and costs nothing while the visualizer is off.
    private static final int VISUAL_RING = 4096;
    private static final int VISUAL_MASK = VISUAL_RING - 1;
    private static final int VISUAL_SAMPLES = 1024;
    private static final float[] visualRing = new float[VISUAL_RING];
    private static volatile int visualWrite;
    private static volatile int visualRead;
    private static volatile int visualSampleRate = 48000;

    // Internal signed A/V sync offset in seconds: positive = audio is heard
    // later than the picture (silence inserted), negative = earlier (input
    // frames dropped). AmbientMediaBridge.setAudioDelay() receives the
    // app-level offset (positive = audio ahead) and negates it before storing
    // here. Read on the audio thread on every input buffer.
    static volatile float audioDelaySeconds;
    private static final float MAX_DELAY_SECONDS = 30f;
    private static final int DELAY_CHUNK_FRAMES = 2048;

    // Signed delay currently scheduled/active in this processor's timeline.
    private long appliedDelayFrames;
    private long pendingSilenceFrames;
    private long pendingSkipFrames;

    // Ambisonics for VR video: 4/9/16-channel ACN/SN3D streams are decoded as
    // first-order ambisonics to virtual speakers rotated by the head pose.
    static volatile boolean ambisonicOn;

    // "Sound from picture" (vs plain stereo): collapse L/R to mono and
    // re-pan it towards where the picture is, following the head. Pan is
    // -1 (source on the left) .. +1 (right); gain is distance attenuation.
    static volatile boolean spatialOn;
    static volatile float spatialPan;
    static volatile float spatialGain = 1f;
    // Head orientation relative to the video screen (Unity quaternion).
    static volatile float headX;
    static volatile float headY;
    static volatile float headZ;
    static volatile float headW = 1f;

    static void setHeadOrientation(float x, float y, float z, float w) {
        headX = x;
        headY = y;
        headZ = z;
        headW = w;
    }

    private static final int BANDS = 3;
    // 16 so 4/9/16-channel ambisonics (first-order subset) can be decoded to
    // stereo binaural here instead of falling into the raw passthrough path.
    private static final int MAX_CHANNELS = 16;
    private static final int COMBS = 4;
    private static final int ALLPASSES = 2;
    private static final int BUFFER = 4096;

    private static final int[][] DELAYS = {
            {97, 131, 181, 233},     // plate: short and bright
            {211, 313, 421, 547},    // short hall
            {311, 457, 613, 787}     // large room
    };
    private static final float[] FEEDBACK = {0.72f, 0.82f, 0.87f};
    private static final int[] ALLPASS_DELAYS = {23, 53};

    private final double[][] z1 = new double[BANDS][MAX_CHANNELS];
    private final double[][] z2 = new double[BANDS][MAX_CHANNELS];
    private final double[] b0 = new double[BANDS];
    private final double[] b1 = new double[BANDS];
    private final double[] b2 = new double[BANDS];
    private final double[] a1 = new double[BANDS];
    private final double[] a2 = new double[BANDS];

    private final float[] comb = new float[MAX_CHANNELS * COMBS * BUFFER];
    private final float[] allPass = new float[MAX_CHANNELS * ALLPASSES * BUFFER];
    private final int[] combPosition = new int[MAX_CHANNELS * COMBS];
    private final int[] allPassPosition = new int[MAX_CHANNELS * ALLPASSES];
    private final float[] toneState = new float[MAX_CHANNELS * 3];

    private int sampleRate = 48000;
    private int channels = 2;
    private boolean neutral = true;
    private boolean passthrough;
    private final AmbientBinaural binaural = new AmbientBinaural();
    private float[] stereo = new float[0];

    private float lastLow = Float.NaN;
    private float lastMid = Float.NaN;
    private float lastHigh = Float.NaN;
    private int lastMode = -1;

    private float[] samples = new float[0];
    private short[] shorts = new short[0];

    @Override
    protected AudioProcessor.AudioFormat onConfigure(AudioProcessor.AudioFormat inputAudioFormat)
            throws AudioProcessor.UnhandledAudioFormatException {
        if (inputAudioFormat.encoding != C.ENCODING_PCM_16BIT
                && inputAudioFormat.encoding != C.ENCODING_PCM_FLOAT) {
            return AudioProcessor.AudioFormat.NOT_SET;
        }

        sampleRate = inputAudioFormat.sampleRate > 0 ? inputAudioFormat.sampleRate : 48000;
        visualSampleRate = sampleRate;
        channels = inputAudioFormat.channelCount;
        passthrough = channels <= 0 || channels > MAX_CHANNELS;
        if (!passthrough) {
            binaural.configure(sampleRate, channels, ambisonicOn);
            android.util.Log.i("AmbientDSP", "PCM DSP attached: " + inputAudioFormat
                    + " -> stereo binaural (" + channels + " ch)");
            return new AudioProcessor.AudioFormat(sampleRate, 2, inputAudioFormat.encoding);
        }

        android.util.Log.i("AmbientDSP", "PCM DSP passthrough: " + inputAudioFormat);
        return inputAudioFormat;
    }

    @Override
    public void queueInput(ByteBuffer inputBuffer) {
        int inCh = channels;
        int bytesPer = inputAudioFormat.encoding == C.ENCODING_PCM_16BIT ? 2 : 4;
        int frameBytes = bytesPer * inCh;

        // Signed audio delay. Positive delay emits silence before consuming
        // input (the output timeline advances while audio content waits);
        // negative delay drops incoming frames before outputting the rest.
        // Both are measured in input frames, so passthrough (>8 channels)
        // gets the same offset.
        if (inCh > 0 && frameBytes > 0) {
            syncDelayTarget();

            if (pendingSilenceFrames > 0) {
                int silenceFrames = (int) Math.min(pendingSilenceFrames, DELAY_CHUNK_FRAMES);
                int outCh = passthrough ? inCh : 2;
                int outBytes = silenceFrames * bytesPer * outCh;
                ByteBuffer output = replaceOutputBuffer(outBytes);
                output.order(ByteOrder.nativeOrder());
                zeroBuffer(output, silenceFrames * outCh, bytesPer);
                output.position(outBytes);
                output.flip();
                pendingSilenceFrames -= silenceFrames;
                return;
            }

            if (pendingSkipFrames > 0) {
                int availableFrames = inputBuffer.remaining() / frameBytes;
                if (availableFrames > 0) {
                    int drop = (int) Math.min(pendingSkipFrames, availableFrames);
                    inputBuffer.position(inputBuffer.position() + drop * frameBytes);
                    pendingSkipFrames -= drop;
                }
                if (pendingSkipFrames > 0 || !inputBuffer.hasRemaining()) {
                    ByteBuffer output = replaceOutputBuffer(0);
                    output.flip();
                    return;
                }
            }
        }

        int bytes = inputBuffer.remaining();
        if (bytes == 0) {
            ByteBuffer output = replaceOutputBuffer(0);
            output.flip();
            return;
        }

        if (passthrough || inCh <= 0 || inCh > MAX_CHANNELS
                || bytes % (bytesPer * inCh) != 0) {
            ByteBuffer output = replaceOutputBuffer(bytes);
            output.order(ByteOrder.nativeOrder());
            output.put(inputBuffer);
            inputBuffer.position(inputBuffer.limit());
            output.flip();
            return;
        }

        int frames = bytes / (bytesPer * inCh);
        int inCount = frames * inCh;
        if (shorts.length < inCount)
            shorts = new short[inCount];
        ensureSamples(inCount);
        if (stereo.length < frames * 2)
            stereo = new float[frames * 2];

        if (inputAudioFormat.encoding == C.ENCODING_PCM_16BIT) {
            ShortBuffer in = inputBuffer.order(ByteOrder.nativeOrder()).asShortBuffer();
            in.get(shorts, 0, inCount);
            for (int i = 0; i < inCount; i++)
                samples[i] = shorts[i] / 32768.0f;
        } else {
            FloatBuffer in = inputBuffer.order(ByteOrder.nativeOrder()).asFloatBuffer();
            in.get(samples, 0, inCount);
        }
        inputBuffer.position(inputBuffer.limit());

        // Live captions tap: raw decoded PCM of the selected track (before
        // DSP / binaural) for TinyASR; lock-free and skipped when disabled.
        if (AmbientAutoSubs.liveCaptureEnabled)
            AmbientAutoSubs.pushLivePcm(samples, frames, inCh, inputAudioFormat.sampleRate);

        if (inCh > 2 || (inCh == 2 && spatialOn)) {
            binaural.configure(sampleRate, inCh, ambisonicOn);
            binaural.updateCoefficients(headX, headY, headZ, headW);
            binaural.render(samples, frames, stereo);
        } else if (inCh == 1) {
            for (int f = 0; f < frames; f++) {
                float v = samples[f];
                stereo[f * 2] = v;
                stereo[f * 2 + 1] = v;
            }
        } else {
            System.arraycopy(samples, 0, stereo, 0, frames * 2);
        }

        // EQ / reverb / limiter run on the stereo binaural mix.
        process(stereo, frames, 2);
        captureVisual(stereo, frames);

        int outBytes = frames * 2 * bytesPer;
        ByteBuffer output = replaceOutputBuffer(outBytes);
        output.order(ByteOrder.nativeOrder());
        if (inputAudioFormat.encoding == C.ENCODING_PCM_16BIT) {
            ShortBuffer out = output.asShortBuffer();
            for (int i = 0; i < frames * 2; i++) {
                int value = Math.round(stereo[i] * 32767.0f);
                if (value > 32767) value = 32767;
                else if (value < -32768) value = -32768;
                out.put(i, (short) value);
            }
        } else {
            FloatBuffer out = output.asFloatBuffer();
            out.put(stereo, 0, frames * 2);
        }
        output.position(outBytes);
        output.flip();
    }

    /** Copies the newest processed stereo frames into the visualizer ring. */
    private static void captureVisual(float[] stereo, int frames) {
        if (frames <= 0) return;
        int w = visualWrite;
        for (int f = 0; f < frames; f++) {
            float value = 0.5f * (stereo[f * 2] + stereo[f * 2 + 1]);
            visualRing[(w + f) & VISUAL_MASK] = value;
        }
        visualWrite = w + frames;
    }

    /**
     * Returns [sampleRate, hasNewData, 1024 mono samples oldest..newest].
     * hasNewData is 0 when playback is paused/stopped since the previous
     * call, so the visualizer can relax to its idle state instead of
     * re-analysing the same frozen buffer.
     */
    public static float[] getAudioVisual() {
        float[] out = new float[2 + VISUAL_SAMPLES];
        int w = visualWrite;
        int fresh = w - visualRead;
        visualRead = w;
        out[0] = visualSampleRate;
        out[1] = fresh > 0 ? 1f : 0f;
        if (fresh > 0) {
            int available = Math.min(w, VISUAL_RING);
            int count = Math.min(VISUAL_SAMPLES, available);
            int start = w - count;
            int dst = 2 + VISUAL_SAMPLES - count;
            for (int i = 0; i < count; i++) {
                out[dst + i] = visualRing[(start + i) & VISUAL_MASK];
            }
        }
        return out;
    }

    @Override
    public boolean isEnded() {
        // Keep the pipeline alive until pending silence has been emitted even
        // when end of stream arrives first (delay changed at the very end).
        return super.isEnded() && pendingSilenceFrames <= 0;
    }

    @Override
    protected void onQueueEndOfStream() {
        // No more input will arrive, so a pending skip cannot be served.
        pendingSkipFrames = 0;
    }

    /**
     * Moves the applied delay towards the Unity-requested value. A positive
     * delta schedules silence, a negative delta schedules skipped input
     * frames. If the user moves the control before a previous change has
     * played out, the pending counters cancel each other first so the net
     * offset always ends up exactly at the requested value.
     */
    private void syncDelayTarget() {
        if (sampleRate <= 0)
            return;

        float seconds = audioDelaySeconds;
        if (Float.isNaN(seconds) || Float.isInfinite(seconds))
            seconds = 0f;
        if (seconds > MAX_DELAY_SECONDS)
            seconds = MAX_DELAY_SECONDS;
        else if (seconds < -MAX_DELAY_SECONDS)
            seconds = -MAX_DELAY_SECONDS;

        long desired = Math.round((double) seconds * sampleRate);
        long delta = desired - appliedDelayFrames;
        if (delta == 0)
            return;

        if (delta > 0) {
            long add = delta;
            long cancel = Math.min(pendingSkipFrames, add);
            pendingSkipFrames -= cancel;
            add -= cancel;
            pendingSilenceFrames += add;
        } else {
            long reduce = -delta;
            long cancel = Math.min(pendingSilenceFrames, reduce);
            pendingSilenceFrames -= cancel;
            reduce -= cancel;
            pendingSkipFrames += reduce;
        }

        appliedDelayFrames = desired;
    }

    private static void zeroBuffer(ByteBuffer buffer, int sampleCount, int bytesPer) {
        if (bytesPer == 2) {
            ShortBuffer out = buffer.asShortBuffer();
            for (int i = 0; i < sampleCount; i++)
                out.put(i, (short) 0);
        } else {
            FloatBuffer out = buffer.asFloatBuffer();
            for (int i = 0; i < sampleCount; i++)
                out.put(i, 0f);
        }
    }

    private void resetDelayState() {
        appliedDelayFrames = 0L;
        pendingSilenceFrames = 0L;
        pendingSkipFrames = 0L;
    }

    private void ensureSamples(int count) {
        if (samples.length < count)
            samples = new float[count];
    }

    @Override
    protected void onFlush() {
        resetDelayState();
        clearState();
        lastMode = -1;
    }

    @Override
    protected void onReset() {
        resetDelayState();
        clearState();
        lastMode = -1;
    }

    private void clearState() {
        for (int band = 0; band < BANDS; band++) {
            java.util.Arrays.fill(z1[band], 0.0);
            java.util.Arrays.fill(z2[band], 0.0);
        }

        java.util.Arrays.fill(comb, 0f);
        java.util.Arrays.fill(allPass, 0f);
        java.util.Arrays.fill(combPosition, 0);
        java.util.Arrays.fill(allPassPosition, 0);
        java.util.Arrays.fill(toneState, 0f);
        binaural.reset();
    }

    private void process(float[] data, int frames, int channelCount) {
        updateCoefficients();

        int mode = reverbMode - 1;

        if (mode != lastMode) {
            lastMode = mode;
            clearState();
        }

        if (mode < 0 || mode >= DELAYS.length)
            mode = -1;

        float mix = mode >= 0 ? clamp01(reverbMix) : 0f;
        float boost = limiterDb > 0.01f ? (float) Math.pow(10.0, limiterDb / 20.0) : 0f;

        // Nothing to do: leave the (already copied) samples untouched so the
        // processor costs nothing while the audio panel is at its defaults.
        if (neutral && mode < 0 && boost <= 0f)
            return;

        float subGain = (float) Math.pow(10.0, reverbSub / 20.0) - 1f;
        float bassGain = (float) Math.pow(10.0, reverbBass / 20.0) - 1f;
        float highGain = (float) Math.pow(10.0, reverbHigh / 20.0) - 1f;

        for (int frame = 0; frame < frames; frame++) {
            int offset = frame * channelCount;

            for (int channel = 0; channel < channelCount; channel++) {
                double x = data[offset + channel];

                if (!neutral) {
                    for (int band = 0; band < BANDS; band++) {
                        double y = b0[band] * x + z1[band][channel];
                        double next = b1[band] * x - a1[band] * y + z2[band][channel];
                        z2[band][channel] = b2[band] * x - a2[band] * y;
                        z1[band][channel] = next;
                        x = clamp((float) y, -8f, 8f);
                    }
                }

                float dry = (float) x;
                float wet = mix > 0f ? wetTone(reverb(dry, channel, mode), channel,
                        subGain, bassGain, highGain) : dry;
                float value = (1f - mix) * dry + mix * wet * 0.55f;

                if (boost > 0f)
                    value = (float) Math.tanh(value * boost) * 0.98f;

                data[offset + channel] = clamp(value, -1f, 1f);
            }
        }
    }

    /**
     * Spatial blend with reverb room separation. Source (mono / stereo /
     * multichannel AC-3) collapses to one scene signal; per-ear balance
     * follows picture vs listener (pan + distance). Panning applies only
     * to dry; reverb send is the UNPANNED dry source, reverb output is
     * room ambience and is not panned by head movement. Same EQ + reverb
     * amount + limiter as the stereo path; no extra rendering work for
     * 5.1 / 7.1 beyond this audio-thread remix.
     */
    private void processSpatial(float[] data, int frames, int channelCount) {
        updateCoefficients();

        int mode = reverbMode - 1;

        if (mode != lastMode) {
            lastMode = mode;
            clearState();
        }

        if (mode < 0 || mode >= DELAYS.length)
            mode = -1;

        float mix = mode >= 0 ? clamp01(reverbMix) : 0f;
        float boost = limiterDb > 0.01f ? (float) Math.pow(10.0, limiterDb / 20.0) : 0f;
        float pan = clamp(spatialPan, -1f, 1f);   // + = picture on the right
        float gain = clamp(spatialGain, 0f, 4f);

        // Linear pan law that keeps a centred picture at full L/R level:
        // pan -1 -> left only, 0 -> both, +1 -> right only.
        float leftGain = (pan > 0f ? 1f - pan : 1f) * gain;
        float rightGain = (pan < 0f ? 1f + pan : 1f) * gain;

        float subGain = (float) Math.pow(10.0, reverbSub / 20.0) - 1f;
        float bassGain = (float) Math.pow(10.0, reverbBass / 20.0) - 1f;
        float highGain = (float) Math.pow(10.0, reverbHigh / 20.0) - 1f;

        for (int frame = 0; frame < frames; frame++) {
            int offset = frame * channelCount;

            // One scene signal. Original L/R are not artificially narrowed;
            // multichannel content contributes center / surrounds to mono.
            float mono = 0f;
            for (int channel = 0; channel < channelCount; channel++)
                mono += data[offset + channel];

            mono /= channelCount;

            double x = mono;

            if (!neutral) {
                for (int band = 0; band < BANDS; band++) {
                    double y = b0[band] * x + z1[band][0];
                    double next = b1[band] * x - a1[band] * y + z2[band][0];
                    z2[band][0] = b2[band] * x - a2[band] * y;
                    z1[band][0] = next;
                    x = clamp((float) y, -8f, 8f);
                }
            }

            float dry = (float) x;
            float pannedLeft = dry * leftGain;
            float pannedRight = dry * rightGain;

            float wetLeft = 0f;
            float wetRight = 0f;

            if (mix > 0f) {
                wetLeft = wetTone(reverb(dry, 0, mode), 0, subGain, bassGain, highGain);
                wetRight = wetTone(reverb(dry, 1, mode), 1, subGain, bassGain, highGain);
            }

            float valueLeft = (1f - mix) * pannedLeft + mix * wetLeft * 0.55f;
            float valueRight = (1f - mix) * pannedRight + mix * wetRight * 0.55f;

            if (boost > 0f) {
                valueLeft = (float) Math.tanh(valueLeft * boost) * 0.98f;
                valueRight = (float) Math.tanh(valueRight * boost) * 0.98f;
            }

            data[offset] = clamp(valueLeft, -1f, 1f);
            data[offset + 1] = clamp(valueRight, -1f, 1f);

            // Spatial rendering is mono scene + stereo room; don't leak
            // unpanned original center/surround or duplicate content.
            for (int channel = 2; channel < channelCount; channel++)
                data[offset + channel] = 0f;
        }
    }

    private void updateCoefficients() {
        float low = lowDb;
        float mid = midDb;
        float high = highDb;

        if (Float.compare(low, lastLow) == 0 && Float.compare(mid, lastMid) == 0
                && Float.compare(high, lastHigh) == 0) {
            return;
        }

        lastLow = low;
        lastMid = mid;
        lastHigh = high;

        neutral = Math.abs(low) < 0.01f && Math.abs(mid) < 0.01f && Math.abs(high) < 0.01f;

        if (neutral)
            return;

        set(0, lowShelf(low, 250f, sampleRate));
        set(1, peaking(mid, 1200f, 1f, sampleRate));
        set(2, highShelf(high, 3500f, sampleRate));

        for (int band = 0; band < BANDS; band++) {
            if (!Double.isFinite(b0[band]) || !Double.isFinite(b1[band])
                    || !Double.isFinite(b2[band]) || !Double.isFinite(a1[band])
                    || !Double.isFinite(a2[band])
                    || Math.abs(b0[band]) > 4.0 || Math.abs(b1[band]) > 4.0
                    || Math.abs(b2[band]) > 4.0 || Math.abs(a1[band]) > 2.0
                    || Math.abs(a2[band]) > 1.0) {
                neutral = true;
                return;
            }
        }

        for (int band = 0; band < BANDS; band++) {
            java.util.Arrays.fill(z1[band], 0.0);
            java.util.Arrays.fill(z2[band], 0.0);
        }
    }

    private void set(int band, double[] raw) {
        double a0 = raw[3];
        b0[band] = raw[0] / a0;
        b1[band] = raw[1] / a0;
        b2[band] = raw[2] / a0;
        a1[band] = raw[4] / a0;
        a2[band] = raw[5] / a0;
    }

    private float reverb(float input, int channel, int mode) {
        if (mode < 0 || mode >= DELAYS.length)
            return input;

        float feedback = FEEDBACK[mode];
        float sum = 0f;

        for (int k = 0; k < COMBS; k++) {
            int index = channel * COMBS + k;
            int position = combPosition[index];
            int slot = index * BUFFER + position;
            float delayed = comb[slot];
            comb[slot] = input + delayed * feedback;
            int length = DELAYS[mode][k];
            combPosition[index] = position + 1 >= length ? 0 : position + 1;
            sum += delayed;
        }

        float signal = sum * 0.30f;

        for (int j = 0; j < ALLPASSES; j++) {
            int index = channel * ALLPASSES + j;
            int position = allPassPosition[index];
            int slot = index * BUFFER + position;
            float delayed = allPass[slot];
            float output = -signal + delayed;
            allPass[slot] = signal + output * 0.5f;
            int length = ALLPASS_DELAYS[j];
            allPassPosition[index] = position + 1 >= length ? 0 : position + 1;
            signal = output;
        }

        return signal;
    }

    private float wetTone(float wet, int channel, float subGain, float bassGain, float highGain) {
        int index = channel * 3;

        float sub = toneState[index] + 0.008f * (wet - toneState[index]);
        toneState[index] = sub;
        float bass = toneState[index + 1] + 0.032f * (wet - toneState[index + 1]);
        toneState[index + 1] = bass;
        float high = toneState[index + 2] + 0.33f * (wet - toneState[index + 2]);
        toneState[index + 2] = high;

        // Shelves: keep the full-band signal and add the boosted/cut low or
        // high band on top. (Mixing toward the low-pass instead cancelled the
        // effect, which made the reverb tone controls feel dead.)
        return wet + sub * subGain + bass * bassGain + (wet - high) * highGain;
    }

    private static float clamp01(float value) {
        return value < 0f ? 0f : (value > 1f ? 1f : value);
    }

    private static float clamp(float value, float min, float max) {
        return value < min ? min : (value > max ? max : value);
    }

    // RBJ cookbook biquads, identical to SpatialAudioFilter in C#.

    private static double[] lowShelf(double db, double frequency, double rate) {
        double a = Math.pow(10.0, db / 40.0);
        double w = 2.0 * Math.PI * frequency / rate;
        double c = Math.cos(w);
        double alpha = Math.sin(w) / 2.0 * Math.sqrt(2.0);
        double s = 2.0 * Math.sqrt(a) * alpha;
        double am = a - 1.0;
        double ap = a + 1.0;

        return new double[]{
                a * (ap - am * c + s),
                2.0 * a * (am - ap * c),
                a * (ap - am * c - s),
                ap + am * c + s,
                -2.0 * (am + ap * c),
                ap + am * c - s
        };
    }

    private static double[] highShelf(double db, double frequency, double rate) {
        double a = Math.pow(10.0, db / 40.0);
        double w = 2.0 * Math.PI * frequency / rate;
        double c = Math.cos(w);
        double alpha = Math.sin(w) / 2.0 * Math.sqrt(2.0);
        double s = 2.0 * Math.sqrt(a) * alpha;
        double am = a - 1.0;
        double ap = a + 1.0;

        return new double[]{
                a * (ap + am * c + s),
                -2.0 * a * (am + ap * c),
                a * (ap + am * c - s),
                ap - am * c + s,
                2.0 * (am - ap * c),
                ap - am * c - s
        };
    }

    private static double[] peaking(double db, double frequency, double q, double rate) {
        double a = Math.pow(10.0, db / 40.0);
        double w = 2.0 * Math.PI * frequency / rate;
        double c = Math.cos(w);
        double alpha = Math.sin(w) / (2.0 * q);

        return new double[]{
                1.0 + alpha * a,
                -2.0 * c,
                1.0 - alpha * a,
                1.0 + alpha / a,
                -2.0 * c,
                1.0 - alpha / a
        };
    }
}
