import java.util.Arrays;

/**
 * Parametric head-related binaural renderer for multichannel PCM.
 *
 * Channels of the decoded stream are treated as virtual loudspeakers placed
 * around the listener (ITU-like 5.1 / 7.1 layout). Each speaker is rendered
 * to both ears with an interaural time delay (Woodworth spherical-head
 * model), interaural level difference and a frequency-dependent head-shadow
 * low-pass, plus a simple high-frequency front/back cue. The virtual speaker
 * layout is anchored to the video screen frame: Unity sends the head
 * orientation relative to the screen, so turning the head rotates all
 * sources around the listener and sounds stay where they were in the room.
 *
 * This is intentionally dependency-free (no HRTF data set): the goal is a
 * convincing, head-tracked 360-degree sound field for surround films on
 * headphones, not a certified HRTF database.
 */
final class AmbientBinaural {
    // 12 virtual speaker channels are also used to decode first-order
    // ambisonics; surround layouts only use the first 8.
    private static final int MAX_CHANNELS = 12;
    private static final int AMBI_SPEAKERS = 12;
    // Normalises a plane wave over the 12-speaker FOA projection so the
    // binaural output level matches the surround path.
    private static final float AMBI_GAIN =
            (float) (1.0 / Math.sqrt(AMBI_SPEAKERS * 7.0 / 3.0));
    private static final float[] AMBI_X = new float[AMBI_SPEAKERS];
    private static final float[] AMBI_Y = new float[AMBI_SPEAKERS];
    private static final float[] AMBI_Z = new float[AMBI_SPEAKERS];

    static {
        // 12 icosahedron vertices in screen coordinates: X right, Y up,
        // Z front. Used as virtual loudspeakers for ACN/SN3D ambisonics.
        final double p = (1.0 + Math.sqrt(5.0)) / 2.0;
        final double s = 1.0 / Math.sqrt(1.0 + p * p);
        final float[][] dirs = {
                {0f, (float) s, (float) (s * p)},
                {0f, (float) s, (float) (-s * p)},
                {0f, (float) -s, (float) (s * p)},
                {0f, (float) -s, (float) (-s * p)},
                {(float) s, (float) (s * p), 0f},
                {(float) s, (float) (-s * p), 0f},
                {(float) -s, (float) (s * p), 0f},
                {(float) -s, (float) (-s * p), 0f},
                {(float) (s * p), 0f, (float) s},
                {(float) (s * p), 0f, (float) -s},
                {(float) (-s * p), 0f, (float) s},
                {(float) (-s * p), 0f, (float) -s}
        };
        for (int i = 0; i < AMBI_SPEAKERS; i++) {
            AMBI_X[i] = dirs[i][0];
            AMBI_Y[i] = dirs[i][1];
            AMBI_Z[i] = dirs[i][2];
        }
    }

    private static final int RING = 64; // > max ITD at 48 kHz (~39 samples)
    private static final double HEAD_RADIUS_M = 0.0875;
    private static final double SOUND_SPEED = 343.0;

    private static final float[] AZ_CENTER = {0f};
    private static final float[] AZ_STEREO = {-30f, 30f};
    private static final float[] AZ_3 = {-30f, 30f, 0f};
    private static final float[] AZ_4 = {-30f, 30f, -110f, 110f};
    private static final float[] AZ_5 = {-30f, 30f, 0f, -110f, 110f};
    private static final float[] AZ_6 = {-30f, 30f, 0f, 0f, -115f, 115f};
    private static final float[] AZ_7 = {-30f, 30f, 0f, -110f, 110f, -150f, 150f};
    private static final float[] AZ_8 = {-30f, 30f, 0f, 0f, -135f, 135f, -90f, 90f};

    private int sampleRate = 48000;
    private int channels;
    private int inputChannels;
    private boolean ambisonic;
    private final float[] ambiSpeakers = new float[MAX_CHANNELS];

    // Per ear, per speaker ring buffers and filter state.
    private final float[][] ringL = new float[MAX_CHANNELS][RING];
    private final float[][] ringR = new float[MAX_CHANNELS][RING];
    private final float[][] lpL = new float[MAX_CHANNELS][2];
    private final float[][] lpR = new float[MAX_CHANNELS][2];
    private int writeIndex;

    // Per-buffer speaker coefficients.
    private final float[] gainL = new float[MAX_CHANNELS];
    private final float[] gainR = new float[MAX_CHANNELS];
    private final float[] delayL = new float[MAX_CHANNELS];
    private final float[] delayR = new float[MAX_CHANNELS];
    private final float[] coeffL = new float[MAX_CHANNELS];
    private final float[] coeffR = new float[MAX_CHANNELS];
    private final float[] presenceL = new float[MAX_CHANNELS];
    private final float[] presenceR = new float[MAX_CHANNELS];
    private boolean[] lfe = new boolean[MAX_CHANNELS];

    private long cachedQuatBits;
    private boolean coeffsDirty = true;

    void configure(int sampleRate, int channelCount, boolean ambisonicMode) {
        this.sampleRate = sampleRate > 0 ? sampleRate : 48000;
        // First-order ambisonics ACN/SN3D: 4 channels, or the first-order
        // subset (W,Y,Z,X = channels 0..3 in ACN order) of 2nd/3rd order
        // 9/16-channel streams. VR video only.
        boolean useAmbi = ambisonicMode
                && (channelCount == 4 || channelCount == 9 || channelCount == 16);
        int speakers = useAmbi ? AMBI_SPEAKERS : channelCount;
        int renderChannels = Math.min(Math.max(0, speakers), MAX_CHANNELS);
        if (renderChannels != this.channels || channelCount != this.inputChannels
                || useAmbi != this.ambisonic) {
            this.channels = renderChannels;
            this.inputChannels = channelCount;
            this.ambisonic = useAmbi;
            reset();
            // Identify LFE: index 3 for 5.1/7.1 layouts.
            Arrays.fill(lfe, false);
            if (!useAmbi && (channelCount == 6 || channelCount == 8))
                lfe[3] = true;
        }
        coeffsDirty = true;
    }

    void reset() {
        for (int c = 0; c < MAX_CHANNELS; c++) {
            Arrays.fill(ringL[c], 0f);
            Arrays.fill(ringR[c], 0f);
            Arrays.fill(lpL[c], 0f);
            Arrays.fill(lpR[c], 0f);
        }
        writeIndex = 0;
        coeffsDirty = true;
    }

    /**
     * Recomputes per-speaker gains, delays and filter coefficients from the
     * current layout and head-relative orientation. Cheap; runs once per
     * decoded audio buffer.
     */
    void updateCoefficients(float qx, float qy, float qz, float qw) {
        long bits = ((long) Float.floatToRawIntBits(qx) << 48)
                ^ ((long) Float.floatToRawIntBits(qy) << 32)
                ^ ((long) Float.floatToRawIntBits(qz) << 16)
                ^ (long) Float.floatToRawIntBits(qw);
        if (!coeffsDirty && bits == cachedQuatBits)
            return;
        cachedQuatBits = bits;
        coeffsDirty = false;

        float len = (float) Math.sqrt(qx * qx + qy * qy + qz * qz + qw * qw);
        if (len < 1e-5f || Float.isNaN(len)) {
            qx = 0f;
            qy = 0f;
            qz = 0f;
            qw = 1f;
        } else {
            qx /= len;
            qy /= len;
            qz /= len;
            qw /= len;
        }

        double itdScale = HEAD_RADIUS_M / SOUND_SPEED * sampleRate;
        for (int c = 0; c < channels; c++) {
            if (lfe[c]) {
                gainL[c] = 0.55f * 0.62f;
                gainR[c] = 0.55f * 0.62f;
                delayL[c] = 0f;
                delayR[c] = 0f;
                coeffL[c] = 1f;
                coeffR[c] = 1f;
                presenceL[c] = 0f;
                presenceR[c] = 0f;
                continue;
            }

            // Speaker direction in screen-local coordinates: X right, Y up, Z front.
            float vx;
            float vy;
            float vz;
            if (ambisonic && c < AMBI_SPEAKERS) {
                vx = AMBI_X[c];
                vy = AMBI_Y[c];
                vz = AMBI_Z[c];
            } else {
                float az = azimuthFor(c, channels);
                float rad = (float) Math.toRadians(az);
                vx = (float) Math.sin(rad);
                vy = 0f;
                vz = (float) Math.cos(rad);
            }

            // Rotate into the listener's head frame with relQ (inverse head * screen).
            float[] head = rotate(qx, qy, qz, qw, vx, vy, vz);
            float hx = clamp(head[0], -1f, 1f);
            float hy = clamp(head[1], -1f, 1f);
            float hz = clamp(head[2], -1f, 1f);

            double relAz = Math.atan2(hx, hz);
            float relEl = (float) Math.asin(hy);
            float lat = (float) Math.abs(hx);                 // 0 centre .. 1 side
            float absAz = (float) Math.abs(relAz);            // 0 front/back .. pi/2 side

            // Woodworth ITD: far ear delayed by a/c * (theta + sin theta).
            double theta = Math.min(Math.PI / 2.0, absAz);
            float itdSamples = (float) (itdScale * (theta + Math.sin(theta)));
            boolean rightSide = relAz >= 0f;
            delayR[c] = rightSide ? 0f : itdSamples;
            delayL[c] = rightSide ? itdSamples : 0f;

            // Interaural level difference + head-shadow low-pass on the far ear.
            float farGain = 1f - 0.52f * lat;
            float nearGain = 1f + 0.04f * lat;
            gainL[c] = (rightSide ? farGain : nearGain) * 0.62f;
            gainR[c] = (rightSide ? nearGain : farGain) * 0.62f;

            float farCut = lpfCoeff(1250f + 17000f * (1f - lat), sampleRate);
            float nearCut = lpfCoeff(20000f, sampleRate);
            coeffL[c] = rightSide ? farCut : nearCut;
            coeffR[c] = rightSide ? nearCut : farCut;

            // Front/back + elevation brightness cue (pinna approximation).
            float presence = 0.22f * hz + 0.18f * (float) Math.sin(relEl);
            presenceL[c] = presence;
            presenceR[c] = presence;
        }
    }

    private static float azimuthFor(int c, int count) {
        switch (count) {
            case 1: return AZ_CENTER[0];
            case 2: return AZ_STEREO[Math.min(c, 1)];
            case 3: return AZ_3[Math.min(c, 2)];
            case 4: return AZ_4[Math.min(c, 3)];
            case 5: return AZ_5[Math.min(c, 4)];
            case 6: return AZ_6[Math.min(c, 5)];
            case 7: return AZ_7[Math.min(c, 6)];
            default: return AZ_8[Math.min(c, 7)];
        }
    }

    /**
     * Renders one buffer of interleaved input samples to interleaved stereo.
     * Input channel count must be this.channels; stereo output has 2 channels.
     */
    void render(float[] input, int frames, float[] stereoOut) {
        int ch = channels;
        int inCh = ambisonic ? inputChannels : ch;
        if (ch <= 0 || ch > MAX_CHANNELS || (!ambisonic && ch > 8)
                || inCh <= 0 || (ambisonic && inCh < 4)) {
            Arrays.fill(stereoOut, 0, frames * 2, 0f);
            return;
        }

        final float hpCoeff = lpfCoeff(3200f, sampleRate);
        for (int frame = 0; frame < frames; frame++) {
            int inBase = frame * inCh;
            if (ambisonic) {
                // ACN order 0..3 = W, Y(left), Z(up), X(front) in SN3D.
                // Virtual speaker decode: W + 2 * (X*front - Y*right + Z*up).
                final float w = input[inBase];
                final float yc = input[inBase + 1];
                final float zc = input[inBase + 2];
                final float xc = input[inBase + 3];
                for (int c = 0; c < ch; c++) {
                    ambiSpeakers[c] = (w + 2f * (xc * AMBI_Z[c]
                            - yc * AMBI_X[c] + zc * AMBI_Y[c])) * AMBI_GAIN;
                }
            }

            float outL = 0f;
            float outR = 0f;

            for (int c = 0; c < ch; c++) {
                float x = ambisonic ? ambiSpeakers[c] : input[inBase + c];
                if (lfe[c]) {
                    outL += x * gainL[c];
                    outR += x * gainR[c];
                    continue;
                }

                float[] rl = ringL[c];
                float[] rr = ringR[c];
                rl[writeIndex] = x;
                rr[writeIndex] = x;

                float dl = readRing(rl, writeIndex, delayL[c]);
                float dr = readRing(rr, writeIndex, delayR[c]);

                // Head-shadow low-pass + front/back high-frequency cue.
                float[] fl = lpL[c];
                fl[0] += coeffL[c] * (dl - fl[0]);     // shadow low-pass
                fl[1] += hpCoeff * (dl - fl[1]);       // 3.2 kHz split for presence
                float l = fl[0] + (dl - fl[1]) * presenceL[c];

                float[] fr = lpR[c];
                fr[0] += coeffR[c] * (dr - fr[0]);
                fr[1] += hpCoeff * (dr - fr[1]);
                float r = fr[0] + (dr - fr[1]) * presenceR[c];

                outL += l * gainL[c];
                outR += r * gainR[c];
            }

            // Soft knee limiter so dense 7.1 mixes never hard-clip.
            outL = softLimit(outL);
            outR = softLimit(outR);

            stereoOut[frame * 2] = outL;
            stereoOut[frame * 2 + 1] = outR;

            writeIndex++;
            if (writeIndex >= RING)
                writeIndex = 0;
        }
    }

    private static float readRing(float[] ring, int writeIndex, float delay) {
        if (delay <= 0.0001f)
            return ring[writeIndex];
        float pos = writeIndex - delay;
        while (pos < 0f)
            pos += RING;
        int i0 = (int) pos;
        float frac = pos - i0;
        int i1 = i0 + 1;
        if (i0 >= RING) i0 -= RING;
        if (i1 >= RING) i1 -= RING;
        return ring[i0] + (ring[i1] - ring[i0]) * frac;
    }

    private static float[] rotate(float qx, float qy, float qz, float qw,
                                  float vx, float vy, float vz) {
        // v' = v + 2 * cross(q.xyz, cross(q.xyz, v) + w * v)
        float cx = qy * vz - qz * vy + qw * vx;
        float cy = qz * vx - qx * vz + qw * vy;
        float cz = qx * vy - qy * vx + qw * vz;
        float rx = vx + 2f * (qy * cz - qz * cy);
        float ry = vy + 2f * (qz * cx - qx * cz);
        float rz = vz + 2f * (qx * cy - qy * cx);
        return new float[]{rx, ry, rz};
    }

    private static float lpfCoeff(float cutoffHz, int sampleRate) {
        float fc = Math.max(200f, Math.min(cutoffHz, sampleRate * 0.45f));
        float c = (float) (1.0 - Math.exp(-2.0 * Math.PI * fc / sampleRate));
        return clamp(c, 0.001f, 1f);
    }

    private static float softLimit(float v) {
        if (v > 0.9f)
            return 0.9f + 0.1f * (float) Math.tanh((v - 0.9f) * 10f);
        if (v < -0.9f)
            return -0.9f - 0.1f * (float) Math.tanh((-v - 0.9f) * 10f);
        return v;
    }

    private static float clamp(float v, float lo, float hi) {
        return v < lo ? lo : (v > hi ? hi : v);
    }
}
