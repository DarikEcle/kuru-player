using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.XR;

namespace KuruPlayer
{
    /// <summary>
    /// Periodic frame timing log. The headset is driven over adb, so the only
    /// practical way to see whether a preset holds its frame budget is to write
    /// fps and worst-case frame time to logcat every few seconds.
    /// </summary>
    public sealed class FrameStats : MonoBehaviour
    {
        private const float Window = 5f;
        private const float Warmup = 4f;

        private static float _lastFps;

        private float _elapsed;
        private float _worst;
        private float _warmup;
        private int _frames;

        // Single shared OVR Metrics poll (once a second). ScreenHud and the
        // render-scale guard read the cached values from AppState, so turning
        // the load/FPS indicator on adds no extra SDK or JNI traffic.
        private float _nextOvrMetricsPoll;
        private bool _ovrMetricsInit;
        private bool _ovrMetricsErrorLogged;

        public VideoScreenController Screen { get; set; }

        /// <summary>Smoothed fps of the last completed window, for the HUD.</summary>
        public static float LastFps => _lastFps;

        private void Start()
        {
            PollOvrInit();
        }

        private void PollOvrInit()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (_ovrMetricsInit)
                return;
            _ovrMetricsInit = true;
            try
            {
                if (OVRMetricsToolSDK.Instance != null)
                    _nextOvrMetricsPoll = Time.unscaledTime + 2f;
            }
            catch (Exception ex)
            {
                _ovrMetricsErrorLogged = true;
                Debug.LogWarning("[KuruPlayer] OVR metrics init failed: " + ex.Message);
            }
#endif
        }

        private void PollOvrMetrics()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (Time.unscaledTime < _nextOvrMetricsPoll)
                return;
            _nextOvrMetricsPoll = Time.unscaledTime + 1f;
            try
            {
                var sdk = OVRMetricsToolSDK.Instance;
                var snapshot = sdk != null ? sdk.GetLatestMetricsSnapshot() : null;
                if (snapshot.HasValue)
                {
                    var value = snapshot.Value;
                    AppState.ReportOvrMetrics(true, value.average_frame_rate,
                        value.stale_frame_count, value.stale_frames_consecutive,
                        value.display_refresh_rate, value.app_gpu_time_microseconds,
                        value.gpu_utilization_percentage);
                    return;
                }
            }
            catch (Exception ex)
            {
                if (!_ovrMetricsErrorLogged)
                {
                    _ovrMetricsErrorLogged = true;
                    Debug.LogWarning("[KuruPlayer] OVR metrics read failed: " + ex.Message);
                }
            }
            AppState.ReportOvrMetrics(false, 0, 0, 0, 0, 0, 0);
#endif
        }

        private void Update()
        {
            PollOvrInit();
            PollOvrMetrics();
            var dt = Time.unscaledDeltaTime;
            AppState.TickRenderLoad(dt);

            _warmup += dt;
            _elapsed += dt;
            _frames++;

            if (dt > _worst)
                _worst = dt;

            if (_elapsed < Window)
                return;

            _lastFps = _frames / _elapsed;

            if (_warmup >= Warmup)
            {
                var profile = AppState.Profile;
                var depth = Screen != null ? Screen.DepthSourceName : "none";
                var depthMs = Screen != null ? Screen.DepthMilliseconds : 0f;

                // Eye targets stay at native density; surface the URP render
                // scale, the real XR eye target size and the UI visibility
                // flag so the log matches what was actually rendered.
                var pipeline = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
                var scale = pipeline != null ? pipeline.renderScale : 1f;
                var eyeWidth = XRSettings.eyeTextureWidth;
                var eyeHeight = XRSettings.eyeTextureHeight;

                Debug.Log($"[KuruPlayer] fps {_lastFps:0.0} (avg {_elapsed / _frames * 1000f:0.0} ms, " +
                          $"worst {_worst * 1000f:0} ms) | 3D {(AppState.ThreeDEnabled ? "on" : "off")} " +
                          $"| ambient {(AppState.AmbientEnabled ? "on" : "off")} " +
                          $"| {profile.displayName} | depth {depth} {depthMs:0} ms " +
                          $"| scale {scale:0.00} preset {AppState.RenderScale:0.00}" +
                          $"{(AppState.RenderScaleAuto ? " auto" : "")} load {AppState.LoadPercent:0}%" +
                          $"{(AppState.LoadIsMeasured ? " (gpu " + AppState.AppGpuTimeMs.ToString("0.0") + "/" + AppState.FrameBudgetMs.ToString("0.0") + "ms dev " + AppState.DeviceGpuUtilizationPercent + "%)" : " (est)")} " +
                          $"src {AppState.SourceResolutionText} eye {eyeWidth}x{eyeHeight} " +
                          $"ui {(AppState.InterfaceVisible ? "on" : "off")}");
            }

            _elapsed = 0f;
            _worst = 0f;
            _frames = 0;
        }
    }
}
