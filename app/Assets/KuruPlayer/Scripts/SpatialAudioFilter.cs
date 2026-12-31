using UnityEngine;

namespace KuruPlayer
{
    /// <summary>
    /// Audio source for the video. Three jobs:
    ///  - "sound from the picture": make the source positional and place it at
    ///    the frame, so turning the head changes where the sound comes from;
    ///  - a gentle three-band EQ (low / mid / high, +/-12 dB);
    ///  - a three-room reverb with a continuous wet/dry mix.
    ///
    /// EQ is three RBJ biquads in OnAudioFilterRead, reverb is a small feedback
    /// delay network. Both run on the audio thread; coefficients are published
    /// as immutable objects from the main thread so a fader cannot tear them.
    /// </summary>
    public sealed class SpatialAudioFilter : MonoBehaviour
    {
        private const int Bands = 3;
        private const int MaxChannels = 2;

        private AudioSource _source;
        private Transform _anchor;

        private float _currentLow;
        private float _currentMid;
        private float _currentHigh;
        private float _lastLow = float.NaN;
        private float _lastMid = float.NaN;
        private float _lastHigh = float.NaN;
        private Gains _gains;

        private readonly double[][] _z1 =
        {
            new double[MaxChannels], new double[MaxChannels], new double[MaxChannels]
        };

        private readonly double[][] _z2 =
        {
            new double[MaxChannels], new double[MaxChannels], new double[MaxChannels]
        };

        // Six damped combs plus four allpass filters per channel. Delay
        // lengths switch with the room preset; feedback sets the decay time
        // and the damping coefficient rolls the metallic highs off the tail.
        private const int Combs = 6;
        private const int AllPasses = 4;
        // The longest comb tap is 5820 samples (hall); the ring buffer
        // must be deep enough that a wrapped read never walks past its end.
        private const int BufferLength = 8192;

        private readonly float[] _comb = new float[MaxChannels * Combs * BufferLength];
        private readonly float[] _allPass = new float[MaxChannels * AllPasses * BufferLength];
        private readonly int[] _combPosition = new int[MaxChannels * Combs];
        private readonly int[] _allPassPosition = new int[MaxChannels * AllPasses];
        private readonly float[] _combDamp = new float[MaxChannels * Combs];

        private float _currentMix;
        private float _masterVolume = 1f;
        private float _boostDb;
        private float _toneSub;
        private float _toneBass;
        private float _toneHigh;
        private readonly float[] _toneState = new float[MaxChannels * 3];
        private int _currentMode = -1;
        private int _lastMode = -1;

        // Longer, mutually prime-ish taps and a softer high end keep the tail
        // airy and diffuse instead of the plastic/ringing tone of the old
        // four-comb network.
        // Longer delays for a real sense of space; separate prime taps for
        // L/R give the room stereo width instead of a mono spring in the
        // middle of the head. Values are samples at 48 kHz (~25-120 ms).
        private static readonly int[][] DelaysLeft =
        {
            new[] { 1200, 1560, 1920, 2280, 2640, 3000 },     // plate (~25-63 ms)
            new[] { 2400, 3120, 3840, 4560, 5280, 5760 },     // hall (~50-120 ms)
            new[] { 1440, 1920, 2400, 2880, 3360, 3840 }      // large room (~30-80 ms)
        };
        private static readonly int[][] DelaysRight =
        {
            new[] { 1260, 1620, 1980, 2340, 2700, 3060 },     // plate
            new[] { 2460, 3180, 3900, 4620, 5340, 5820 },     // hall
            new[] { 1500, 1980, 2460, 2940, 3420, 3900 }      // large room
        };
        // Feedback nudged up for a longer tail (hall ~3-4 s, room ~1.5-2 s),
        // damping lowered so the highs dissolve like real air, not ringing.
        private static readonly float[] Feedback = { 0.82f, 0.90f, 0.84f };
        private static readonly float[] Damping = { 0.28f, 0.18f, 0.35f };
        private static readonly int[] AllPassDelays = { 89, 131, 197, 251 };

        // Pre-delay: a short gap before the reverb tail so the dry signal
        // keeps its transient and the room reads as a space, not a smear.
        // Pre-delay: a short gap before the reverb tail so the dry transient
        // stays clear and the room reads as a space, not a smear. 35 ms at 48 kHz.
        private const int PreDelaySamples = 1680;
        private readonly float[] _preDelayBuffer = new float[MaxChannels * PreDelaySamples];
        private int _preDelayPosition;

        // Early reflections: a handful of short, decaying taps before the
        // main tail. Different per-channel taps place the first bounces
        // around the listener instead of dead centre, which sells the size
        // and shape of the room. 6 taps per mode, 5-40 ms at 48 kHz.
        private const int EarlyBufferLength = 4096;
        private static readonly int[][] EarlyDelays =
        {
            new[] { 1440, 1920, 2400, 2880, 3360, 3840 },     // plate
            new[] { 240, 480, 720, 960, 1440, 1920 },         // hall (closer bounces)
            new[] { 288, 576, 864, 1152, 1440, 1728 }         // large room
        };
        private static readonly float[] EarlyGains = { 0.25f, 0.22f, 0.18f, 0.15f, 0.12f, 0.10f };
        private static readonly float[] EarlyPan = { -0.7f, 0.6f, -0.5f, 0.4f, -0.3f, 0.2f };
        private readonly float[] _earlyBuffer = new float[MaxChannels * EarlyBufferLength];
        private readonly int[] _earlyPosition = new int[MaxChannels];
        private bool _loggedAudioState;

        // Audio that lags behind the picture (AppState.AudioDelay < 0) is
        // delayed on the Unity AudioSource path; the Media3 sidecar handles a
        // positive offset (audio ahead), where samples have to be skipped
        // ahead of the source clock. The lag is a stereo ring buffer whose
        // history is zero-filled on start/seek, so output reads silence until
        // the requested number of frames has been buffered, then plays the
        // input that many frames late. The main thread only publishes the
        // target and (lazily) the ring; positions and contents stay on the
        // audio thread.
        private volatile int _delayTargetFrames;
        private volatile int _delayCapacityFrames;
        private volatile int _delayRate;
        private volatile float[] _delayRing;
        private volatile int _delayResetRequested;
        private int _delayPos;
        private float _delayFrom;
        private float _delayTo;
        private int _delayFadePos;
        private int _delayFadeLen = 1;
        private int _delayTargetSeen;

        public void Attach(Transform anchor)
        {
            _anchor = anchor;
        }

        /// <summary>Drop buffered history so a seek/new clip starts with a clean delay line.</summary>
        public void RequestDelayReset()
        {
            _delayResetRequested = 1;
        }

        private void UpdateDelayTarget()
        {
            var rate = Mathf.Max(8000, AudioSettings.outputSampleRate);
            // Negative AppState.AudioDelay = audio lags behind the picture.
            var seconds = Mathf.Max(0f, -AppState.AudioDelay);
            if (seconds < 0.005f)
                seconds = 0f;

            var ring = _delayRing;

            if (seconds <= 0f)
            {
                // Drop the whole delay line as soon as the offset is back at
                // zero: audio immediately plays undelayed again and the memory
                // (up to ~11 MB at the 30 s limit) is released.
                if (ring != null)
                {
                    _delayRing = null;
                    _delayCapacityFrames = 0;
                    _delayResetRequested = 1;
                }

                _delayTargetFrames = 0;
                return;
            }

            // Allocate only while the Unity source is actually playing, so the
            // Media3 paths (where _audio stays silent) never hold the buffer.
            if ((ring == null || _delayRate != rate) && _source != null && _source.isPlaying)
            {
                var capacity = Mathf.CeilToInt(AppState.AudioDelayLimit * rate) + 4096;
                ring = new float[MaxChannels * capacity];
                _delayCapacityFrames = capacity;
                _delayRate = rate;
                _delayRing = ring;
                _delayResetRequested = 1;
            }

            var frames = Mathf.RoundToInt(seconds * rate);
            if (frames != _delayTargetFrames)
                _delayTargetFrames = frames;
        }

        private void Awake()
        {
            _source = GetComponent<AudioSource>();

            if (_source != null)
            {
                // Logarithmic rolloff for natural attenuation; minDistance
                // matches the typical viewing distance (~4 m) so loudness
                // stays stable while the user moves the frame. spread gives
                // the source width instead of a pinpoint in the middle of
                // the head.
                _source.rolloffMode = AudioRolloffMode.Logarithmic;
                _source.minDistance = 4f;
                _source.maxDistance = 100f;
                _source.dopplerLevel = 0f;
                _source.spread = 45f;
            }
        }

        private void Update()
        {
            if (_source != null)
            {
                // Ramping the blend avoids the click of an instant 2D->3D
                // switch when the clip starts. Faster ramp (0.1 s instead of
                // 0.3 s) so the sound tracks head turns without a lag.
                var blend = AppState.SpatialAudio ? 1f : 0f;
                _source.spatialBlend = Mathf.MoveTowards(_source.spatialBlend, blend,
                    Time.unscaledDeltaTime / 0.1f);

                // The source lives on its own object so it can follow the
                // picture without dragging the player rig. Without this the
                // source sat at the world origin and turning the head did
                // nothing, which made "sound from picture" feel broken.
                if (_anchor != null)
                    _source.transform.position = _anchor.position;
            }

            if (!_loggedAudioState)
            {
                _loggedAudioState = true;
                Debug.Log($"[KuruPlayer] Audio ready: spatial={AppState.SpatialAudio}, " +
                          $"EQ {AppState.EqLow:0.0}/{AppState.EqMid:0.0}/{AppState.EqHigh:0.0} dB, " +
                          $"reverb {AppState.ReverbMode} at {AppState.ReverbMix * 100f:0}%, " +
                          $"rate {AudioSettings.outputSampleRate}.");
            }

            // Gains are ramped, not stepped: a biquad whose coefficients jump
            // mid-clip clicks, and a large jump can ring briefly into silence.
            var step = Time.unscaledDeltaTime * 30f;
            _currentLow = Mathf.MoveTowards(_currentLow, AppState.EqLow, step);
            _currentMid = Mathf.MoveTowards(_currentMid, AppState.EqMid, step);
            _currentHigh = Mathf.MoveTowards(_currentHigh, AppState.EqHigh, step);
            _currentMix = Mathf.MoveTowards(_currentMix, AppState.ReverbMix, step);
            _toneSub = Mathf.MoveTowards(_toneSub, AppState.ReverbSub, step);
            _toneBass = Mathf.MoveTowards(_toneBass, AppState.ReverbBass, step);
            _toneHigh = Mathf.MoveTowards(_toneHigh, AppState.ReverbHigh, step);
            _masterVolume = Mathf.MoveTowards(_masterVolume, AppState.MasterVolume,
                Time.unscaledDeltaTime * 4f);
            _boostDb = Mathf.MoveTowards(_boostDb, AppState.GainBoost, step);

            var mode = AppState.ReverbMode - 1;

            if (mode < 0)
            {
                // "Off" must really disconnect the wet path. Leaving the last
                // mode active kept a tail mixed in even with the button off.
                if (_currentMode >= 0)
                {
                    _currentMode = -1;
                    System.Array.Clear(_comb, 0, _comb.Length);
                    System.Array.Clear(_allPass, 0, _allPass.Length);
                    System.Array.Clear(_combPosition, 0, _combPosition.Length);
                    System.Array.Clear(_allPassPosition, 0, _allPassPosition.Length);
                    System.Array.Clear(_combDamp, 0, _combDamp.Length);
                    System.Array.Clear(_toneState, 0, _toneState.Length);
                    System.Array.Clear(_preDelayBuffer, 0, _preDelayBuffer.Length);
                    _preDelayPosition = 0;
                    System.Array.Clear(_earlyBuffer, 0, _earlyBuffer.Length);
                    System.Array.Clear(_earlyPosition, 0, _earlyPosition.Length);
                }
            }
            else if (mode != _currentMode && mode < DelaysLeft.Length)
            {
                _currentMode = mode;
                System.Array.Clear(_comb, 0, _comb.Length);
                System.Array.Clear(_allPass, 0, _allPass.Length);
                System.Array.Clear(_combPosition, 0, _combPosition.Length);
                System.Array.Clear(_allPassPosition, 0, _allPassPosition.Length);
                System.Array.Clear(_combDamp, 0, _combDamp.Length);
                System.Array.Clear(_toneState, 0, _toneState.Length);
                System.Array.Clear(_preDelayBuffer, 0, _preDelayBuffer.Length);
                _preDelayPosition = 0;
                System.Array.Clear(_earlyBuffer, 0, _earlyBuffer.Length);
                System.Array.Clear(_earlyPosition, 0, _earlyPosition.Length);
            }

            UpdateDelayTarget();

            var low = _currentLow;
            var mid = _currentMid;
            var high = _currentHigh;

            if (Mathf.Approximately(low, _lastLow) && Mathf.Approximately(mid, _lastMid) &&
                Mathf.Approximately(high, _lastHigh))
                return;

            _gains = Gains.Build(low, mid, high, AudioSettings.outputSampleRate);

            // Filter memory belongs to the old curve; carrying it over makes
            // a fader move click.
            for (var band = 0; band < Bands; band++)
            {
                System.Array.Clear(_z1[band], 0, MaxChannels);
                System.Array.Clear(_z2[band], 0, MaxChannels);
            }

            _lastLow = low;
            _lastMid = mid;
            _lastHigh = high;
        }

        private void OnAudioFilterRead(float[] data, int channels)
        {
            var gains = _gains;

            if (gains == null)
                return;

            try
            {
                Process(data, channels, gains);

                // Music visualizer tap: the processed output feeds a lock-free
                // ring that the visualizer reads on the main thread only while
                // it is actually on screen.
                AudioVisualTap.SampleRate = Mathf.Max(8000, AudioSettings.outputSampleRate);
                AudioVisualTap.Write(data, channels);
            }
            catch
            {
                // An audio callback must never throw: that tears down the
                // source and silences the film.
            }
        }

        private void Process(float[] data, int channels, Gains gains)
        {
            var count = Mathf.Min(channels, MaxChannels);
            var mix = _currentMode >= 0 ? _currentMix : 0f;
            var samples = data.Length / channels;

            var ring = _delayRing;
            var capacity = ring != null ? _delayCapacityFrames : 0;
            var useRing = ring != null && count > 0 && capacity > 0 &&
                          ring.Length >= MaxChannels * capacity;

            if (useRing)
            {
                if (_delayResetRequested != 0)
                {
                    _delayResetRequested = 0;
                    System.Array.Clear(ring, 0, ring.Length);
                    _delayPos = 0;
                    _delayFrom = _delayTargetFrames;
                    _delayTo = _delayTargetFrames;
                    _delayFadePos = _delayFadeLen;
                    _delayTargetSeen = _delayTargetFrames;
                }

                var target = _delayTargetFrames;
                if (target != _delayTargetSeen)
                {
                    var progress = _delayFadeLen > 0
                        ? Mathf.Clamp01(_delayFadePos / (float)_delayFadeLen)
                        : 1f;
                    _delayFrom = _delayFrom + (_delayTo - _delayFrom) * progress;
                    _delayTo = target;
                    _delayFadePos = 0;
                    _delayFadeLen = Mathf.Max(1, (_delayRate > 0 ? _delayRate : 48000) / 100);
                    _delayTargetSeen = target;
                }

                if (_delayPos >= capacity)
                    _delayPos = 0;
            }

            for (var sample = 0; sample < samples; sample++)
            {
                var offset = sample * channels;

                for (var channel = 0; channel < count; channel++)
                {
                    var x = (double)data[offset + channel];

                    if (!gains.Neutral)
                    {
                        for (var band = 0; band < Bands; band++)
                        {
                            // Transposed direct form II.
                            var y = gains.B0[band] * x + _z1[band][channel];
                            var z1 = gains.B1[band] * x - gains.A1[band] * y + _z2[band][channel];
                            _z2[band][channel] = gains.B2[band] * x - gains.A2[band] * y;
                            _z1[band][channel] = z1;
                            x = Mathf.Clamp((float)y, -8f, 8f);
                        }
                    }

                    var dry = (float)x;
                    var delayedDry = PreDelay(dry, channel);
                    var early = EarlyReflections(delayedDry, channel, _currentMode);
                    var wet = mix > 0f ? WetTone(Reverb(early, channel, _currentMode), channel) : early;
                    var value = ((1f - mix) * dry + mix * wet * 0.55f) * _masterVolume;

                    if (_boostDb > 0.01f)
                    {
                        value *= Mathf.Pow(10f, _boostDb / 20f);
                        // Soft limiter: never exceed the device's headroom,
                        // even with the gain fader at maximum.
                        value = (float)System.Math.Tanh(value) * 0.98f;
                    }

                    data[offset + channel] = Mathf.Clamp(value, -1f, 1f);
                }

                if (!useRing)
                    continue;

                var pos = _delayPos;

                for (var c = 0; c < count; c++)
                    ring[c * capacity + pos] = data[offset + c];

                float delay;
                if (_delayFrom != _delayTo && _delayFadePos < _delayFadeLen)
                {
                    _delayFadePos++;
                    var progress = _delayFadePos / (float)_delayFadeLen;
                    delay = _delayFrom + (_delayTo - _delayFrom) * progress;
                }
                else
                {
                    delay = _delayTo;
                    _delayFrom = _delayTo;
                }

                if (delay > 0.0005f)
                {
                    var maxDelay = capacity - 2f;
                    if (delay > maxDelay)
                        delay = maxDelay;

                    var read = pos - delay;
                    while (read < 0f)
                        read += capacity;

                    var i0 = (int)read;
                    var frac = read - i0;
                    var i1 = i0 + 1 < capacity ? i0 + 1 : 0;

                    for (var c = 0; c < count; c++)
                    {
                        var baseIndex = c * capacity;
                        var a = ring[baseIndex + i0];
                        var b = ring[baseIndex + i1];
                        data[offset + c] = a + (b - a) * frac;
                    }
                }

                _delayPos = pos + 1 >= capacity ? 0 : pos + 1;
            }
        }

        /// <summary>Short gap before the tail so the dry transient stays clear.
        /// A few milliseconds of silence make the room feel like a space
        /// instead of smearing the attack into the reverb.</summary>
        private float PreDelay(float input, int channel)
        {
            var slot = channel * PreDelaySamples + _preDelayPosition;
            var delayed = _preDelayBuffer[slot];
            _preDelayBuffer[slot] = input;
            if (channel == MaxChannels - 1)
                _preDelayPosition = (_preDelayPosition + 1) % PreDelaySamples;
            return delayed;
        }

        /// <summary>Early reflections: a handful of short, decaying taps that
        /// place the first bounces around the listener before the main tail.
        /// Different per-channel taps spread them into stereo instead of
        /// dead centre.</summary>
        private float EarlyReflections(float input, int channel, int mode)
        {
            if (mode < 0 || mode >= DelaysLeft.Length)
                return input;

            var sum = 0f;
            var taps = EarlyDelays[mode % EarlyDelays.Length];
            for (var i = 0; i < taps.Length; i++)
            {
                var index = channel * EarlyBufferLength + _earlyPosition[channel];
                _earlyBuffer[index] = input;
                var delayIndex = (index - taps[i] + MaxChannels * EarlyBufferLength) % (MaxChannels * EarlyBufferLength);
                sum += _earlyBuffer[delayIndex] * EarlyGains[i];
            }
            _earlyPosition[channel] = (_earlyPosition[channel] + 1) % EarlyBufferLength;

            // Simple panning for stereo width: the two channels lean apart.
            var pan = EarlyPan[channel % EarlyPan.Length];
            return sum * (1f - Mathf.Abs(pan));
        }

        private float Reverb(float input, int channel, int mode)
        {
            if (mode < 0 || mode >= DelaysLeft.Length)
                return input;

            var feedback = Feedback[mode];
            var damping = Damping[mode];
            var dampingKeep = 1f - damping;
            var sum = 0f;

            for (var k = 0; k < Combs; k++)
            {
                var index = channel * Combs + k;
                var position = _combPosition[index];
                var slot = index * BufferLength + position;
                var delayed = _comb[slot];

                // One-pole low-pass inside the feedback path. Without it the
                // network rings at a fixed frequency and the tail sounds
                // plastic; with it the highs dissolve like real air.
                var filtered = delayed * dampingKeep + _combDamp[index] * damping;
                _combDamp[index] = filtered;

                _comb[slot] = input + filtered * feedback;
                // A small per-channel offset decorrelates the two tails, so
                // the room reads as wide air around the listener instead of a
                // single mono spring in the middle of the head.
                var length = (channel == 0 ? DelaysLeft[mode][k] : DelaysRight[mode][k]) + channel * 23;
                _combPosition[index] = position + 1 >= length ? 0 : position + 1;
                sum += delayed;
            }

            // Six taps: normalise so the wet path is not louder than before.
            var signal = sum * 0.20f;

            for (var j = 0; j < AllPasses; j++)
            {
                var index = channel * AllPasses + j;
                var position = _allPassPosition[index];
                var slot = index * BufferLength + position;
                var delayed = _allPass[slot];
                var output = -signal + delayed;
                _allPass[slot] = signal + output * 0.5f;
                var length = AllPassDelays[j] + channel * 13;
                _allPassPosition[index] = position + 1 >= length ? 0 : position + 1;
                signal = output;
            }

            return signal;
        }

        /// <summary>
        /// Colour the reverb tail itself: a sub shelf, a bass shelf and a
        /// high shelf. This is what makes the wet signal feel like a club or
        /// a small stage instead of thinning out the low end.
        /// </summary>
        private float WetTone(float wet, int channel)
        {
            var index = channel * 3;

            var sub = _toneState[index] + 0.008f * (wet - _toneState[index]);
            _toneState[index] = sub;
            var bass = _toneState[index + 1] + 0.032f * (wet - _toneState[index + 1]);
            _toneState[index + 1] = bass;
            var high = _toneState[index + 2] + 0.33f * (wet - _toneState[index + 2]);
            _toneState[index + 2] = high;

            var subGain = Mathf.Pow(10f, _toneSub / 20f) - 1f;
            var bassGain = Mathf.Pow(10f, _toneBass / 20f) - 1f;
            var highGain = Mathf.Pow(10f, _toneHigh / 20f) - 1f;

            return wet + (sub - wet) * subGain + (bass - wet) * bassGain + (wet - high) * highGain;
        }

        /// <summary>Immutable set of normalised biquad coefficients.</summary>
        private sealed class Gains
        {
            public readonly double[] B0 = new double[Bands];
            public readonly double[] B1 = new double[Bands];
            public readonly double[] B2 = new double[Bands];
            public readonly double[] A1 = new double[Bands];
            public readonly double[] A2 = new double[Bands];
            public bool Neutral;

            public static Gains Build(float lowDb, float midDb, float highDb, int sampleRate)
            {
                var result = new Gains();
                result.Neutral = Mathf.Abs(lowDb) < 0.01f && Mathf.Abs(midDb) < 0.01f &&
                                 Mathf.Abs(highDb) < 0.01f;

                if (result.Neutral)
                    return result;

                var rate = Mathf.Max(8000f, sampleRate);
                result.Set(0, LowShelf(lowDb, 250f, rate));
                result.Set(1, Peaking(midDb, 1200f, 1f, rate));
                result.Set(2, HighShelf(highDb, 3500f, rate));

                // A bad coefficient must never reach the audio thread: it
                // turns into NaNs and the AudioSource goes silent.
                for (var band = 0; band < Bands; band++)
                {
                    if (!double.IsFinite(result.B0[band]) || !double.IsFinite(result.B1[band]) ||
                        !double.IsFinite(result.B2[band]) || !double.IsFinite(result.A1[band]) ||
                        !double.IsFinite(result.A2[band]) ||
                        System.Math.Abs(result.B0[band]) > 4.0 ||
                        System.Math.Abs(result.B1[band]) > 4.0 ||
                        System.Math.Abs(result.B2[band]) > 4.0 ||
                        System.Math.Abs(result.A1[band]) > 2.0 ||
                        System.Math.Abs(result.A2[band]) > 1.0)
                    {
                        return new Gains { Neutral = true };
                    }
                }

                return result;
            }

            private void Set(int band, double[] raw)
            {
                var a0 = raw[3];
                B0[band] = raw[0] / a0;
                B1[band] = raw[1] / a0;
                B2[band] = raw[2] / a0;
                A1[band] = raw[4] / a0;
                A2[band] = raw[5] / a0;
            }

            // RBJ cookbook: returns b0, b1, b2, a0, a1, a2.
            private static double[] LowShelf(double db, double frequency, double rate)
            {
                var a = System.Math.Pow(10.0, db / 40.0);
                var w = 2.0 * System.Math.PI * frequency / rate;
                var c = System.Math.Cos(w);
                var alpha = System.Math.Sin(w) / 2.0 * System.Math.Sqrt(2.0);
                var s = 2.0 * System.Math.Sqrt(a) * alpha;
                var am = a - 1.0;
                var ap = a + 1.0;

                return new[]
                {
                    a * (ap - am * c + s),
                    2.0 * a * (am - ap * c),
                    a * (ap - am * c - s),
                    ap + am * c + s,
                    -2.0 * (am + ap * c),
                    ap + am * c - s
                };
            }

            private static double[] HighShelf(double db, double frequency, double rate)
            {
                var a = System.Math.Pow(10.0, db / 40.0);
                var w = 2.0 * System.Math.PI * frequency / rate;
                var c = System.Math.Cos(w);
                var alpha = System.Math.Sin(w) / 2.0 * System.Math.Sqrt(2.0);
                var s = 2.0 * System.Math.Sqrt(a) * alpha;
                var am = a - 1.0;
                var ap = a + 1.0;

                return new[]
                {
                    a * (ap + am * c + s),
                    -2.0 * a * (am + ap * c),
                    a * (ap + am * c - s),
                    ap - am * c + s,
                    2.0 * (am - ap * c),
                    ap - am * c - s
                };
            }

            private static double[] Peaking(double db, double frequency, double q, double rate)
            {
                var a = System.Math.Pow(10.0, db / 40.0);
                var w = 2.0 * System.Math.PI * frequency / rate;
                var c = System.Math.Cos(w);
                var alpha = System.Math.Sin(w) / (2.0 * q);

                return new[]
                {
                    1.0 + alpha * a,
                    -2.0 * c,
                    1.0 - alpha * a,
                    1.0 + alpha / a,
                    -2.0 * c,
                    1.0 - alpha / a
                };
            }
        }
    }
}
