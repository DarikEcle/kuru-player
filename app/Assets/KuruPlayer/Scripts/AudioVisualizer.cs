using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace KuruPlayer
{
    /// <summary>
    /// Lock-free PCM tap written on the Unity audio thread
    /// (SpatialAudioFilter.OnAudioFilterRead) and read by the visualizer on
    /// the main thread. Only used when the audio goes through Unity's
    /// AudioSource; on Android Media3 audio is tapped in AmbientAudioProcessor.
    /// </summary>
    public static class AudioVisualTap
    {
        public const int FftSize = 1024;
        private const int RingSize = 4096;
        private const int RingMask = RingSize - 1;
        private static readonly float[] Ring = new float[RingSize];
        private static int _write;
        private static int _read;
        public static volatile int SampleRate = 48000;

        public static void Write(float[] data, int channels)
        {
            if (data == null || channels <= 0)
                return;

            var frames = data.Length / channels;
            if (frames <= 0)
                return;

            var used = channels < 8 ? channels : 8;
            var w = _write; // single audio-thread writer
            for (var f = 0; f < frames; f++)
            {
                var offset = f * channels;
                var sum = 0f;
                for (var c = 0; c < used; c++)
                    sum += data[offset + c];
                Ring[(w + f) & RingMask] = sum / used;
            }
            _write = w + frames;
        }

        /// <summary>Copies the newest window; returns false when no new audio arrived.</summary>
        public static bool Read(float[] dst)
        {
            var w = _write;
            var fresh = w - _read;
            _read = w;
            if (fresh <= 0)
                return false;

            for (var i = 0; i < dst.Length; i++)
                dst[i] = 0f;

            var count = Mathf.Min(dst.Length, RingSize);
            var start = w - count;
            var dstOffset = dst.Length - count;
            for (var i = 0; i < count; i++)
                dst[dstOffset + i] = Ring[(start + i) & RingMask];
            return true;
        }

        public static void Reset()
        {
            _read = _write;
        }
    }

    /// <summary>
    /// Real-time audio analysis shared by every visualizer mode: 32 log
    /// spaced spectrum bands, four broad bands (bass / low-mid / high-mid /
    /// high), RMS loudness, spectral centroid (brightness) and a simple beat
    /// detector. Runs 20 FFTs per second on 1024 samples, only while the
    /// visualizer is actually visible; all buffers are reused, no GC.
    /// </summary>
    public static class AudioVisualEngine
    {
        public const int Bands = 32;
        private const int N = AudioVisualTap.FftSize;

        public static float Bass { get; private set; }
        public static float LowMid { get; private set; }
        public static float HighMid { get; private set; }
        public static float High { get; private set; }
        public static float Kick { get; private set; }
        public static float Snare { get; private set; }
        public static float Hat { get; private set; }
        public static float Rms { get; private set; }
        public static float Centroid { get; private set; }
        public static float Beat { get; private set; }
        public static readonly float[] Spectrum = new float[Bands];

        private static readonly float[] Pcm = new float[N];
        private static readonly float[] Re = new float[N];
        private static readonly float[] Im = new float[N];
        private static readonly float[] Hann = new float[N];
        private static readonly int[] BitRev = new int[N];
        private static readonly float[] CosTable = new float[N / 2];
        private static readonly float[] SinTable = new float[N / 2];
        private static readonly float[] BandTarget = new float[Bands];

        private static bool _tablesReady;
        private static float _pollAccum;
        private static float _targetBass;
        private static float _targetLowMid;
        private static float _targetHighMid;
        private static float _targetHigh;
        private static float _targetKick;
        private static float _targetSnare;
        private static float _targetHat;
        private static float _targetRms;
        private static float _targetCentroid;
        private static float _beatAverage;
        private static float _beatCooldown;
        private static float _beatHold;
        private static int _sampleRate = 48000;

        public static void Reset()
        {
            Bass = LowMid = HighMid = High = Kick = Snare = Hat = Rms = Centroid = Beat = 0f;
            _pollAccum = 0f;
            _beatCooldown = 0f;
            _beatHold = 0f;
            _beatAverage = 0f;
            _targetBass = _targetLowMid = _targetHighMid = _targetHigh = 0f;
            _targetKick = _targetSnare = _targetHat = 0f;
            _targetRms = _targetCentroid = 0f;
            for (var i = 0; i < Bands; i++)
            {
                Spectrum[i] = 0f;
                BandTarget[i] = 0f;
            }
        }

        public static void Update(float deltaTime, bool useMedia3)
        {
            if (deltaTime <= 0f)
                return;
            if (deltaTime > 0.1f)
                deltaTime = 0.1f;

            _pollAccum += deltaTime;
            if (_pollAccum >= 0.05f)
            {
                _pollAccum = 0f;
                if (ReadPcm(useMedia3))
                    Analyze();
                else
                    SilenceTargets();
            }

            _beatCooldown -= deltaTime;
            _beatHold = Mathf.Max(0f, _beatHold - deltaTime);
            var beatTarget = _beatHold > 0f ? 1f : 0f;

            // Visualizer levels are deliberately smoothed much slower than
            // the raw analyser: music should breathe through the scenes, not
            // make them jump between frames.
            var attack = 1f - Mathf.Exp(-6.5f * deltaTime);
            var release = 1f - Mathf.Exp(-2.4f * deltaTime);
            Bass = Approach(Bass, _targetBass, attack, release);
            LowMid = Approach(LowMid, _targetLowMid, attack, release);
            HighMid = Approach(HighMid, _targetHighMid, attack, release);
            High = Approach(High, _targetHigh, attack, release);
            Rms = Approach(Rms, _targetRms, attack, release);
            Centroid = Approach(Centroid, _targetCentroid, release, release);

            var beatAttack = 1f - Mathf.Exp(-10f * deltaTime);
            var beatRelease = 1f - Mathf.Exp(-2.0f * deltaTime);
            Beat = Approach(Beat, beatTarget, beatAttack, beatRelease);

            // Drum envelopes use a faster attack than the broad bands so a
            // kick punches brightness and snare/hat hits sharpen contrast.
            var drumAttack = 1f - Mathf.Exp(-18f * deltaTime);
            var drumRelease = 1f - Mathf.Exp(-4.5f * deltaTime);
            Kick = Approach(Kick, _targetKick, drumAttack, drumRelease);
            Snare = Approach(Snare, _targetSnare, drumAttack, drumRelease);
            Hat = Approach(Hat, _targetHat, drumAttack, drumRelease);

            var bandAttack = 1f - Mathf.Exp(-8f * deltaTime);
            var bandRelease = 1f - Mathf.Exp(-2.8f * deltaTime);
            for (var i = 0; i < Bands; i++)
                Spectrum[i] = Approach(Spectrum[i], BandTarget[i], bandAttack, bandRelease);
        }

        private static float Approach(float current, float target, float attack, float release)
        {
            return Mathf.Lerp(current, target, target > current ? attack : release);
        }

        private static void SilenceTargets()
        {
            _targetBass = 0f;
            _targetLowMid = 0f;
            _targetHighMid = 0f;
            _targetHigh = 0f;
            _targetKick = 0f;
            _targetSnare = 0f;
            _targetHat = 0f;
            _targetRms = 0f;
            _targetCentroid = 0f;
            _beatAverage = 0f;
            _beatHold = 0f;
            for (var i = 0; i < Bands; i++)
                BandTarget[i] = 0f;
        }

        private static bool ReadPcm(bool useMedia3)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (useMedia3 && MediaBridge.IsAvailable)
            {
                var data = MediaBridge.GetAudioVisual();
                if (data != null && data.Length >= 2 + N)
                {
                    var rate = Mathf.RoundToInt(data[0]);
                    if (rate >= 8000)
                        _sampleRate = rate;
                    if (data[1] < 0.5f)
                        return false;
                    Array.Copy(data, 2, Pcm, 0, N);
                    return true;
                }
            }
#endif
            if (AudioVisualTap.Read(Pcm))
            {
                _sampleRate = Mathf.Clamp(AudioVisualTap.SampleRate, 8000, 192000);
                return true;
            }

            return false;
        }

        private static void EnsureTables()
        {
            if (_tablesReady)
                return;
            _tablesReady = true;

            const float twoPi = 6.28318530718f;
            for (var i = 0; i < N; i++)
                Hann[i] = 0.5f - 0.5f * Mathf.Cos(twoPi * i / (N - 1));

            const int bits = 10; // log2(1024)
            for (var i = 0; i < N; i++)
            {
                var v = i;
                var rev = 0;
                for (var b = 0; b < bits; b++)
                {
                    rev = (rev << 1) | (v & 1);
                    v >>= 1;
                }
                BitRev[i] = rev;
            }

            for (var k = 0; k < N / 2; k++)
            {
                var angle = -twoPi * k / N;
                CosTable[k] = Mathf.Cos(angle);
                SinTable[k] = Mathf.Sin(angle);
            }
        }

        private static void Analyze()
        {
            EnsureTables();
            var rate = Mathf.Max(8000, _sampleRate);

            var meanSq = 0f;
            for (var i = 0; i < N; i++)
            {
                var s = Pcm[i];
                meanSq += s * s;
                Re[i] = s * Hann[i];
                Im[i] = 0f;
            }
            meanSq /= N;

            for (var i = 0; i < N; i++)
            {
                var j = BitRev[i];
                if (j <= i)
                    continue;
                var tr = Re[i];
                Re[i] = Re[j];
                Re[j] = tr;
                var ti = Im[i];
                Im[i] = Im[j];
                Im[j] = ti;
            }

            for (var size = 2; size <= N; size <<= 1)
            {
                var half = size >> 1;
                var step = N / size;
                for (var start = 0; start < N; start += size)
                {
                    for (var k = 0; k < half; k++)
                    {
                        var wr = CosTable[k * step];
                        var wi = SinTable[k * step];
                        var idx = start + k + half;
                        var tr = Re[idx] * wr - Im[idx] * wi;
                        var ti = Re[idx] * wi + Im[idx] * wr;
                        Re[idx] = Re[start + k] - tr;
                        Im[idx] = Im[start + k] - ti;
                        Re[start + k] += tr;
                        Im[start + k] += ti;
                    }
                }
            }

            var maxBin = N / 2;
            var invN = 4f / N; // single-sided Hann-normalised amplitude
            var totalMag = 0f;
            var weighted = 0f;
            var bassPower = 0f;
            var lowMidPower = 0f;
            var highMidPower = 0f;
            var highPower = 0f;
            var kickPower = 0f;
            var snarePower = 0f;
            var hatPower = 0f;

            for (var k = 1; k < maxBin; k++)
            {
                var m = Mathf.Sqrt(Re[k] * Re[k] + Im[k] * Im[k]) * invN;
                Im[k] = m;
                var freq = k * rate / (float)N;
                totalMag += m;
                weighted += freq * m;
                if (freq < 250f)
                    bassPower += m * m;
                else if (freq < 2000f)
                    lowMidPower += m * m;
                else if (freq < 8000f)
                    highMidPower += m * m;
                else
                    highPower += m * m;

                // Drum-oriented sub-bands: kick body, snare crack and
                // hi-hat sizzle. They are smoothed separately below so the
                // shader can use them for brightness and contrast.
                if (freq >= 40f && freq < 180f)
                    kickPower += m * m;
                if (freq >= 1200f && freq < 5000f)
                    snarePower += m * m;
                if (freq >= 6000f && freq < 15000f)
                    hatPower += m * m;
            }

            const float fMin = 32f;
            const float fMax = 16000f;
            for (var b = 0; b < Bands; b++)
            {
                var f0 = fMin * Mathf.Pow(fMax / fMin, b / (float)Bands);
                var f1 = fMin * Mathf.Pow(fMax / fMin, (b + 1) / (float)Bands);
                var k0 = Mathf.Clamp(Mathf.FloorToInt(f0 * N / rate), 1, maxBin - 1);
                var k1 = Mathf.Clamp(Mathf.CeilToInt(f1 * N / rate), k0 + 1, maxBin);
                var power = 0f;
                var count = 0;
                for (var k = k0; k < k1; k++)
                {
                    power += Im[k] * Im[k];
                    count++;
                }
                var amp = Mathf.Sqrt(power / Mathf.Max(1, count));
                var fc = Mathf.Sqrt(Mathf.Max(1f, f0 * f1));
                var tilt = Mathf.Clamp(Mathf.Pow(fc / 250f, 0.5f), 1f, 6f);
                BandTarget[b] = Mathf.Pow(Mathf.Clamp01(amp * tilt * 1.9f), 0.6f);
            }

            var bassAmp = Mathf.Sqrt(bassPower) * 1.35f;
            var lowMidAmp = Mathf.Sqrt(lowMidPower) * 1.65f;
            var highMidAmp = Mathf.Sqrt(highMidPower) * 2.3f;
            var highAmp = Mathf.Sqrt(highPower) * 3.1f;
            var kickAmp = Mathf.Sqrt(kickPower) * 2.3f;
            var snareAmp = Mathf.Sqrt(snarePower) * 4.2f;
            var hatAmp = Mathf.Sqrt(hatPower) * 4.0f;

            _targetBass = Mathf.Pow(Mathf.Clamp01(bassAmp), 0.55f);
            _targetLowMid = Mathf.Pow(Mathf.Clamp01(lowMidAmp), 0.55f);
            _targetHighMid = Mathf.Pow(Mathf.Clamp01(highMidAmp), 0.55f);
            _targetHigh = Mathf.Pow(Mathf.Clamp01(highAmp), 0.55f);
            _targetKick = Mathf.Pow(Mathf.Clamp01(kickAmp), 0.55f);
            _targetSnare = Mathf.Pow(Mathf.Clamp01(snareAmp), 0.58f);
            _targetHat = Mathf.Pow(Mathf.Clamp01(hatAmp), 0.58f);
            _targetRms = Mathf.Pow(Mathf.Clamp01(Mathf.Sqrt(meanSq) * 2.8f), 0.7f);

            var centroidFreq = totalMag > 1e-6f ? weighted / totalMag : 0f;
            _targetCentroid = Mathf.Clamp01(Mathf.Log(1f + centroidFreq / 60f) /
                                            Mathf.Log(1f + 16000f / 60f));

            _beatAverage = Mathf.Lerp(_beatAverage, bassAmp, 0.08f);
            if (_beatCooldown <= 0f && bassAmp > _beatAverage * 1.35f + 0.06f)
            {
                // Hold a short target pulse; Update() eases Beat toward it.
                _beatHold = Mathf.Max(_beatHold, 0.16f);
                _beatCooldown = 0.28f;
            }
        }
    }

    /// <summary>
    /// Draws the procedural audio visualizer. One transparent material on
    /// the shared "KuruPlayer/AudioVisualizer" shader renders either a square
    /// / round frame at the video screen position (a child of the screen
    /// transform, so drag / follow-head / zoom keep working) or a 180 degree
    /// sphere around the viewer. Shown automatically for audio-only tracks
    /// and, when enabled, instead of the video picture while sound continues.
    /// </summary>
    public sealed class AudioVisualizerController : MonoBehaviour
    {
        private const float SphereRadius = 20f;
        private const float MaxHalfHeightDegrees = 29f;
        // The 180 degree sphere fills the whole view, so rendering its
        // procedural shader per-eye at the XR eye resolution is far heavier
        // than the flat frame. Render it once into a fixed 2:1 texture and
        // sample that on the dome instead.
        private const int SphereTextureWidth = 1920;
        private const int SphereTextureHeight = 960;

        private Camera _camera;
        private VideoPlayerController _video;
        private VideoScreenController _screen;
        private AmbientDomeController _dome;

        private Material _material;
        private Material _sphereDisplayMaterial;
        private RenderTexture _sphereRT;
        private Mesh _quadMesh;
        private Mesh _sphereMesh;
        private GameObject _flatGo;
        private GameObject _sphereGo;
        private MeshRenderer _flatRenderer;
        private MeshRenderer _sphereRenderer;
        private Texture2D _spectrumTex;
        private readonly Color[] _spectrumPixels = new Color[AudioVisualEngine.Bands];

        private bool _active;
        private bool _showSphere;
        private bool _loggedState;
        private bool _tablesApplied;

        public bool Active => _active;

        public void Initialize(Camera camera, VideoPlayerController video,
            VideoScreenController screen, AmbientDomeController dome)
        {
            _camera = camera;
            _video = video;
            _screen = screen;
            _dome = dome;

            var shader = Shader.Find("KuruPlayer/AudioVisualizer");
            if (shader == null)
                Debug.LogWarning("[KuruPlayer] AudioVisualizer shader not found");
            _material = new Material(shader != null ? shader : Shader.Find("Unlit/Color"))
            {
                name = "AudioVisualizer"
            };

            var sphereShader = Shader.Find("KuruPlayer/AudioVisualizerSphere");
            if (sphereShader != null)
            {
                _sphereDisplayMaterial = new Material(sphereShader) { name = "AudioVisualizerSphere" };
                _sphereRT = new RenderTexture(SphereTextureWidth, SphereTextureHeight, 0,
                    RenderTextureFormat.ARGB32, RenderTextureReadWrite.Default)
                {
                    name = "VisualizerSphereRT",
                    filterMode = FilterMode.Bilinear,
                    wrapMode = TextureWrapMode.Clamp,
                    useMipMap = false,
                    autoGenerateMips = false
                };
                _sphereRT.Create();
                _sphereDisplayMaterial.SetTexture("_MainTex", _sphereRT);
            }

            _quadMesh = BuildQuadMesh();
            _sphereMesh = BuildSphereMesh(SphereRadius, 90f, 96, 48);

            // Flat / round frame: a child of the video screen transform in
            // front of the viewer. The screen's own ApplyPlacement positions
            // and rotates it every frame (drag, follow head, eye height).
            _flatGo = new GameObject("Visualizer Flat");
            _flatGo.transform.SetParent(_screen != null ? _screen.transform : transform, false);
            _flatGo.transform.localPosition = Vector3.zero;
            _flatGo.transform.localRotation = Quaternion.identity;
            _flatGo.transform.localScale = Vector3.one * 2f;
            var flatFilter = _flatGo.AddComponent<MeshFilter>();
            flatFilter.sharedMesh = _quadMesh;
            _flatRenderer = _flatGo.AddComponent<MeshRenderer>();
            _flatRenderer.sharedMaterial = _material;
            _flatRenderer.shadowCastingMode = ShadowCastingMode.Off;
            _flatRenderer.receiveShadows = false;
            _flatRenderer.lightProbeUsage = LightProbeUsage.Off;
            _flatRenderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
            _flatGo.SetActive(false);

            // 180 degree dome: centred on the head every LateUpdate. In VR
            // video mode it follows the VrVideoSphere orientation, so the
            // existing stick orbit / snap / recenter controls rotate it too.
            _sphereGo = new GameObject("Visualizer Sphere");
            _sphereGo.transform.SetParent(transform, false);
            var sphereFilter = _sphereGo.AddComponent<MeshFilter>();
            sphereFilter.sharedMesh = _sphereMesh;
            _sphereRenderer = _sphereGo.AddComponent<MeshRenderer>();
            _sphereRenderer.sharedMaterial = _sphereDisplayMaterial != null ? _sphereDisplayMaterial : _material;
            _sphereRenderer.shadowCastingMode = ShadowCastingMode.Off;
            _sphereRenderer.receiveShadows = false;
            _sphereRenderer.lightProbeUsage = LightProbeUsage.Off;
            _sphereRenderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
            _sphereGo.SetActive(false);

            _spectrumTex = new Texture2D(AudioVisualEngine.Bands, 1, TextureFormat.RGBA32, false, true)
            {
                name = "VisualizerSpectrum",
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };
            _material.SetTexture("_SpectrumTex", _spectrumTex);

            AudioVisualEngine.Reset();
        }

        private void Update()
        {
            if (_material == null)
                return;

            var mode = AppState.AudioVisualMode;
            var audioOnly = _video != null && _video.IsAudioOnly;
            var replaceVideo = AppState.AudioVisualReplacesVideo && !audioOnly &&
                               _video != null && _video.VideoTexture != null;
            var active = mode != AudioVisualMode.Off && (audioOnly || replaceVideo);
            var shape = AppState.AudioVisualShape;
            var showFlat = active && shape != AudioVisualShape.Sphere180;
            var showSphere = active && shape == AudioVisualShape.Sphere180;

            if (active)
                AudioVisualEngine.Update(Time.unscaledDeltaTime, _video != null && _video.UsesMedia3Audio);
            else if (_active)
                AudioVisualEngine.Reset();

            _active = active;
            _showSphere = showSphere;

            if (_flatGo != null && _flatGo.activeSelf != showFlat)
                _flatGo.SetActive(showFlat);
            if (_sphereGo != null && _sphereGo.activeSelf != showSphere)
                _sphereGo.SetActive(showSphere);

            if (_screen != null)
                _screen.SetVisualizerActive(active);
            if (_dome != null)
                _dome.Suppressed = active;

            if (active)
            {
                if (showFlat)
                    PlaceFlat();
                if (showSphere)
                    UpdateSphereTransform();
                PushUniforms();
                if (showSphere && _sphereRT != null && _sphereDisplayMaterial != null)
                {
                    var previous = RenderTexture.active;
                    Graphics.SetRenderTarget(_sphereRT);
                    GL.Clear(true, true, Color.clear);
                    Graphics.Blit(Texture2D.blackTexture, _sphereRT, _material);
                    RenderTexture.active = previous;
                }
            }

            if (active != _loggedState)
            {
                _loggedState = active;
                Debug.Log($"[KuruPlayer] Audio visualizer {(active ? "ON" : "OFF")} " +
                          $"mode={AppState.AudioVisualModeName} shape={AppState.AudioVisualShapeName} " +
                          $"audioOnly={audioOnly} replacesVideo={replaceVideo}");
            }
        }

        private void LateUpdate()
        {
            if (_showSphere && _sphereGo != null && _sphereGo.activeSelf)
                UpdateSphereTransform();
        }

        private void PlaceFlat()
        {
            if (_flatGo == null)
                return;

            var profile = AppState.Profile;
            var halfWidth = Mathf.Tan(profile.screenWidthDegrees * 0.5f * Mathf.Deg2Rad);
            var halfHeight = Mathf.Min(halfWidth, Mathf.Tan(MaxHalfHeightDegrees * Mathf.Deg2Rad));
            var side = Mathf.Max(0.3f, 2f * profile.screenDistance * halfHeight);
            _flatGo.transform.localPosition = Vector3.zero;
            _flatGo.transform.localRotation = Quaternion.identity;
            _flatGo.transform.localScale = Vector3.one * side;
        }

        private void UpdateSphereTransform()
        {
            if (_sphereGo == null || _camera == null)
                return;

            var rotation = Quaternion.identity;
            if (AppState.IsVrVideo && _screen != null && _screen.VrSphere != null)
                rotation = _screen.VrSphere.transform.rotation;

            _sphereGo.transform.SetPositionAndRotation(_camera.transform.position, rotation);
        }

        private void PushUniforms()
        {
            if (!_tablesApplied)
            {
                _tablesApplied = true;
                _material.SetTexture("_SpectrumTex", _spectrumTex);
            }

            _material.SetFloat("_Mode", Mathf.Clamp((int)AppState.AudioVisualMode - 1, 0, 7));
            _material.SetFloat("_Shape", (float)(int)AppState.AudioVisualShape);
            _material.SetFloat("_Palette", (float)(int)AppState.AudioVisualPalette);
            _material.SetFloat("_Hue", AppState.AudioVisualHue);
            _material.SetFloat("_HueAuto", AppState.AudioVisualHueAuto ? 1f : 0f);
            _material.SetFloat("_Reactivity", AppState.AudioVisualReactivity);
            _material.SetFloat("_Bass", AudioVisualEngine.Bass);
            _material.SetFloat("_LowMid", AudioVisualEngine.LowMid);
            _material.SetFloat("_HighMid", AudioVisualEngine.HighMid);
            _material.SetFloat("_High", AudioVisualEngine.High);
            _material.SetFloat("_Kick", AudioVisualEngine.Kick);
            _material.SetFloat("_Snare", AudioVisualEngine.Snare);
            _material.SetFloat("_Hat", AudioVisualEngine.Hat);
            _material.SetFloat("_Rms", AudioVisualEngine.Rms);
            _material.SetFloat("_Centroid", AudioVisualEngine.Centroid);
            _material.SetFloat("_Beat", AudioVisualEngine.Beat);

            for (var i = 0; i < AudioVisualEngine.Bands; i++)
            {
                var v = AudioVisualEngine.Spectrum[i];
                _spectrumPixels[i] = new Color(v, v, v, 1f);
            }
            _spectrumTex.SetPixels(_spectrumPixels);
            _spectrumTex.Apply(false, false);
        }

        private void OnDestroy()
        {
            if (_flatGo != null)
                Destroy(_flatGo);
            if (_sphereGo != null)
                Destroy(_sphereGo);
            if (_material != null)
                Destroy(_material);
            if (_sphereDisplayMaterial != null)
                Destroy(_sphereDisplayMaterial);
            if (_sphereRT != null)
            {
                _sphereRT.Release();
                Destroy(_sphereRT);
            }
            if (_quadMesh != null)
                Destroy(_quadMesh);
            if (_sphereMesh != null)
                Destroy(_sphereMesh);
            if (_spectrumTex != null)
                Destroy(_spectrumTex);
        }

        /// <summary>Unit square in the XY plane, front face toward -Z, UV 0..1.</summary>
        private static Mesh BuildQuadMesh()
        {
            var mesh = new Mesh { name = "VisualizerQuad" };
            mesh.vertices = new[]
            {
                new Vector3(-0.5f, -0.5f, 0f),
                new Vector3(0.5f, -0.5f, 0f),
                new Vector3(-0.5f, 0.5f, 0f),
                new Vector3(0.5f, 0.5f, 0f)
            };
            mesh.uv = new[]
            {
                new Vector2(0f, 0f),
                new Vector2(1f, 0f),
                new Vector2(0f, 1f),
                new Vector2(1f, 1f)
            };
            // Same winding as the video screen: front face toward -Z (viewer).
            mesh.triangles = new[] { 0, 2, 1, 1, 2, 3 };
            mesh.RecalculateBounds();
            return mesh;
        }

        /// <summary>
        /// Front half-sphere with equirectangular UVs (u = yaw -90..90,
        /// v = latitude -90..90), matching VrVideoSphere's mesh so the same
        /// shader coordinates fill the 180 degree view.
        /// </summary>
        private static Mesh BuildSphereMesh(float radius, float yawLimit, int yawSegments, int latSegments)
        {
            var vertices = new Vector3[(yawSegments + 1) * (latSegments + 1)];
            var uvs = new Vector2[vertices.Length];
            var triangles = new int[yawSegments * latSegments * 6];
            var index = 0;

            for (var y = 0; y <= latSegments; y++)
            {
                var lat = Mathf.Lerp(-90f, 90f, (float)y / latSegments);
                var v = (float)y / latSegments;
                for (var x = 0; x <= yawSegments; x++)
                {
                    var yaw = Mathf.Lerp(-yawLimit, yawLimit, (float)x / yawSegments);
                    var direction = Quaternion.Euler(-lat, yaw, 0f) * Vector3.forward;
                    vertices[index] = direction * radius;
                    uvs[index] = new Vector2((float)x / yawSegments, v);
                    index++;
                }
            }

            var t = 0;
            for (var y = 0; y < latSegments; y++)
            {
                for (var x = 0; x < yawSegments; x++)
                {
                    var a = y * (yawSegments + 1) + x;
                    var b = a + 1;
                    var c = a + (yawSegments + 1);
                    var d = c + 1;
                    // Seen from inside the sphere.
                    triangles[t++] = a;
                    triangles[t++] = b;
                    triangles[t++] = c;
                    triangles[t++] = b;
                    triangles[t++] = d;
                    triangles[t++] = c;
                }
            }

            var mesh = new Mesh { name = "VisualizerSphere" };
            mesh.vertices = vertices;
            mesh.uv = uvs;
            mesh.triangles = triangles;
            mesh.bounds = new Bounds(Vector3.zero, Vector3.one * (radius * 2.1f));
            return mesh;
        }
    }
}
