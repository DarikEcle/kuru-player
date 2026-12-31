using System.Collections;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace KuruPlayer
{
    public sealed partial class AppUI
    {
        /// <summary>
        /// Builds the launch card: a large neon wordmark and three "loading"
        /// dots over the ambient dome, matching the start.png reference. The
        /// rest of the panel is hidden for the duration, so the scene behind
        /// shows through. It sits on the same world-space canvas, so it works
        /// in VR without a second camera or a screen-space overlay (which
        /// headsets do not show).
        /// </summary>
        private void BuildSplash(RectTransform root)
        {
            var go = new GameObject("Splash", typeof(RectTransform), typeof(CanvasGroup));
            go.transform.SetParent(root, false);

            var rect = (RectTransform)go.transform;
            Stretch(rect);
            rect.SetAsLastSibling();

            _splashLayer = go;
            _splashGroup = go.GetComponent<CanvasGroup>();
            _splashGroup.alpha = 0f;
            _splashGroup.interactable = false;
            _splashGroup.blocksRaycasts = false;

            const float logoHeight = 214f;
            const float logoWidth = logoHeight * 1024f / 456f;
            _splashLogo = CreateLogo(rect, "SplashLogo",
                550f - logoWidth * 0.5f, 250f, logoHeight);

            if (_splashLogo != null)
            {
                // The launch wordmark keeps its neon halo; the panel and
                // About logos draw with a separate, halo-free material. A
                // dedicated instance also lets the burst animate without
                // touching the steady chrome logo.
                _splashLogoMaterial = CreateGlowLogoMaterial();
                if (_splashLogoMaterial != null)
                    _splashLogo.material = _splashLogoMaterial;
            }

            for (var i = 0; i < _splashDots.Length; i++)
            {
                var dot = CreateImage(rect, "SplashDot" + i,
                    new Color(1f, 1f, 1f, 0f), 0f, 0f, 9f, 9f);
                dot.sprite = RoundedSprite(4);
                dot.type = Image.Type.Simple;
                PlaceTopLeft(dot.rectTransform, 532f + i * 34f, 566f, 9f, 9f);
                _splashDots[i] = dot;
            }
        }

        private IEnumerator PlaySplashThenIntro()
        {
            // Debug hold (ui-debug.txt = "splash") keeps the card on screen
            // for adb inspection instead of the timed launch sequence.
            if (_splashHold)
            {
                yield return HoldSplash();
                yield break;
            }

            yield return PlaySplash();
            yield return PlayIntro();

            // The browser and chrome stay hidden through both the launch card
            // and the intro flourish. Restoring them between the two exposed
            // the previous folder's file icons for ~1.5 s before the main
            // interface appeared, especially on TorrServe / "open with"
            // launches where a video is already starting underneath.
            RestoreUiAfterSplash();

            // Clean install: scoped storage hides .txt/.md/encrypted files
            // until All files access is granted; ask once now that the UI is up.
            MaybeRequestAllFilesAccess();
        }

        /// <summary>Debug-only: keeps the splash visible and animating so it
        /// can be photographed over adb without racing the 2.5 s window.</summary>
        private IEnumerator HoldSplash()
        {
            if (_splashLayer == null || _splashGroup == null)
                yield break;

            Debug.Log("[KuruPlayer] Splash hold requested.");
            HideUiForSplash();

            var logoRect = _splashLogo != null ? _splashLogo.rectTransform : null;
            var logoHome = logoRect != null ? logoRect.anchoredPosition : Vector2.zero;
            var startedAt = Time.realtimeSinceStartup;
            var lastSeedTick = -1;

            _splashGroup.alpha = 1f;

            while (true)
            {
                var elapsed = Time.realtimeSinceStartup - startedAt;

                var glitch = 0f;
                if (elapsed < 0.9f)
                    glitch = Mathf.Lerp(0.95f, 0.2f, elapsed / 0.9f);
                else if (elapsed % 2.4f < 0.12f)
                    glitch = 0.45f;

                if (_splashLogoMaterial != null)
                {
                    var tick = Mathf.FloorToInt(elapsed * 24f);
                    if (tick != lastSeedTick)
                    {
                        lastSeedTick = tick;
                        _splashLogoMaterial.SetFloat("_GlitchSeed", tick * 0.731f);
                        _splashLogoMaterial.SetFloat("_VhsSeed", tick * 0.731f);
                    }

                    _splashLogoMaterial.SetFloat("_Glitch", glitch);
                    _splashLogoMaterial.SetFloat("_RgbSplit", glitch * 0.014f);
                    _splashLogoMaterial.SetFloat("_Vhs", Mathf.Clamp01(0.38f + glitch * 0.62f));
                    _splashLogoMaterial.SetFloat("_Pulse",
                        1f + Mathf.Sin(elapsed * 9.5f) * 0.035f);
                }

                if (logoRect != null && glitch > 0.18f)
                {
                    var dx = (Mathf.PerlinNoise(elapsed * 71f, 0.37f) * 2f - 1f) * 9f * glitch;
                    var dy = (Mathf.PerlinNoise(0.61f, elapsed * 83f) * 2f - 1f) * 3f * glitch;
                    logoRect.anchoredPosition = logoHome + new Vector2(dx, dy);
                }

                var active = Mathf.FloorToInt(elapsed / 0.42f) % _splashDots.Length;
                for (var i = 0; i < _splashDots.Length; i++)
                {
                    if (_splashDots[i] == null)
                        continue;

                    var on = i == active;
                    _splashDots[i].color = new Color(1f, 1f, 1f, on ? 0.92f : 0.22f);
                }

                // Defense in depth: keep the launch card above anything that
                // might still be created under the canvas while it is up.
                _splashLayer.transform.SetAsLastSibling();
                yield return null;
            }
        }

        private IEnumerator PlaySplash()
        {
            if (_splashLayer == null || _splashGroup == null)
                yield break;

            Debug.Log("[KuruPlayer] Splash start.");
            HideUiForSplash();

            if (_splashLogo != null)
            {
                var lr = _splashLogo.rectTransform;
                Debug.Log("[KuruPlayer] Splash logo rect " + lr.rect +
                    " world " + lr.position + " scale " + lr.lossyScale +
                    " shader " + (_splashLogo.material != null &&
                        _splashLogo.material.shader != null
                            ? _splashLogo.material.shader.name : "null") +
                    " tex " + (_splashLogo.texture != null
                        ? _splashLogo.texture.name : "null"));
            }

            var logoRect = _splashLogo != null ? _splashLogo.rectTransform : null;
            var logoHome = logoRect != null ? logoRect.anchoredPosition : Vector2.zero;
            var startedAt = Time.realtimeSinceStartup;
            const float duration = 2.55f;
            const float fadeSeconds = 0.5f;
            // How long past its normal end the launch card may wait for the
            // background depth warm-up before fading out anyway.
            const float warmupHoldLimit = 3f;
            var fadeWindowStart = startedAt + duration - fadeSeconds;
            var holdDeadline = startedAt + duration + warmupHoldLimit;
            var fadeStartedAt = -1f;
            var lastSeedTick = -1;

            while (true)
            {
                var now = Time.realtimeSinceStartup;
                var elapsed = now - startedAt;

                // Normally the fade-out starts at 2.05 s. While the depth model
                // is still warming up on its background thread, keep the card
                // opaque instead: the TFLite/GPU init burst then reads as a
                // slightly longer splash rather than hitching the panel and
                // intro that appear right after the fade.
                if (fadeStartedAt < 0f && now >= fadeWindowStart)
                {
                    var warmupSettled = _screen == null || !_screen.DepthPrewarmPending;

                    if (warmupSettled || now >= holdDeadline)
                    {
                        fadeStartedAt = now;
                        var held = now - fadeWindowStart;
                        if (held > 0.05f)
                            Debug.Log($"[KuruPlayer] Splash held {held:0.00} s for depth warm-up.");
                    }
                }

                float fadeOut;
                if (fadeStartedAt >= 0f)
                {
                    var faded = (now - fadeStartedAt) / fadeSeconds;
                    if (faded >= 1f)
                        break;
                    fadeOut = 1f - Mathf.Clamp01(faded);
                }
                else
                {
                    fadeOut = 1f;
                }

                var fadeIn = Mathf.Clamp01(elapsed / 0.22f);
                _splashGroup.alpha = Mathf.Min(fadeIn, fadeOut);

                // Glitch envelope: a hard burst on reveal, then two short
                // re-tears while the sign "warms up".
                var glitch = 0f;
                if (elapsed < 0.7f)
                    glitch = Mathf.Lerp(0.95f, 0.15f, elapsed / 0.7f);
                else if (elapsed >= 1.05f && elapsed < 1.18f)
                    glitch = 0.62f;
                else if (elapsed >= 1.62f && elapsed < 1.70f)
                    glitch = 0.48f;
                else if (elapsed >= 2.02f && elapsed < 2.06f)
                    glitch = 0.34f;

                glitch *= fadeOut;

                if (_splashLogoMaterial != null)
                {
                    var tick = Mathf.FloorToInt(elapsed * 24f);
                    if (tick != lastSeedTick)
                    {
                        lastSeedTick = tick;
                        _splashLogoMaterial.SetFloat("_GlitchSeed", tick * 0.731f);
                        _splashLogoMaterial.SetFloat("_VhsSeed", tick * 0.731f);
                    }

                    _splashLogoMaterial.SetFloat("_Glitch", glitch);
                    _splashLogoMaterial.SetFloat("_RgbSplit", glitch * 0.014f);
                    // VHS tape layer: always alive while the sign is lit, and
                    // swelling with every glitch burst; dissolves with it.
                    _splashLogoMaterial.SetFloat("_Vhs",
                        Mathf.Clamp01(0.38f + glitch * 0.62f) * fadeOut);
                    // Mains hum: a slow shimmer plus a brief dip near the end
                    // of the opening burst.
                    var pulse = 1f + Mathf.Sin(elapsed * 9.5f) * 0.035f;
                    if (elapsed > 0.82f && elapsed < 0.96f)
                        pulse *= 0.72f;

                    _splashLogoMaterial.SetFloat("_Pulse", pulse * fadeOut);
                }

                if (logoRect != null)
                {
                    if (glitch > 0.18f)
                    {
                        var dx = (Mathf.PerlinNoise(elapsed * 71f, 0.37f) * 2f - 1f) * 9f * glitch;
                        var dy = (Mathf.PerlinNoise(0.61f, elapsed * 83f) * 2f - 1f) * 3f * glitch;
                        logoRect.anchoredPosition = logoHome + new Vector2(dx, dy);
                    }
                    else logoRect.anchoredPosition = logoHome;
                }

                // Three dots light in sequence, like the reference splash.
                var active = Mathf.FloorToInt(elapsed / 0.42f) % _splashDots.Length;
                for (var i = 0; i < _splashDots.Length; i++)
                {
                    if (_splashDots[i] == null)
                        continue;

                    var on = i == active;
                    var alpha = (on ? 0.92f : 0.22f) * fadeOut;
                    _splashDots[i].color = new Color(1f, 1f, 1f, alpha);
                }

                // Defense in depth: keep the launch card above anything that
                // might still be created under the canvas while it is up.
                _splashLayer.transform.SetAsLastSibling();
                yield return null;
            }

            _splashGroup.alpha = 0f;

            // The splash owns its glow material; the chrome and About
            // logos use a separate halo-free instance.
            ResetSplashMaterial();
            if (_splashLogoMaterial != null)
                Destroy(_splashLogoMaterial);
            _splashLogoMaterial = null;

            Destroy(_splashLayer);
            _splashLayer = null;
            _splashGroup = null;
            _splashLogo = null;

            Debug.Log("[KuruPlayer] Splash end.");
        }

        private readonly List<(GameObject go, bool active)> _splashHidden =
            new List<(GameObject go, bool active)>();
        private bool _splashUiHidden;
        private bool _splashPendingRelist;
        private string _splashPendingPath;

        /// <summary>Hides every other canvas child for the launch card so the
        /// ambient dome shows instead of the panel, matching start.png. Safe
        /// to call repeatedly: the original active states are recorded once
        /// and restored only after the splash and the intro flourish.</summary>
        private void HideUiForSplash()
        {
            var parent = transform;

            if (!_splashUiHidden)
            {
                _splashUiHidden = true;
                _splashHidden.Clear();

                for (var i = 0; i < parent.childCount; i++)
                {
                    var child = parent.GetChild(i).gameObject;
                    if (child == _splashLayer)
                        continue;

                    _splashHidden.Add((child, child.activeSelf));
                }
            }

            for (var i = 0; i < parent.childCount; i++)
            {
                var child = parent.GetChild(i).gameObject;
                if (child != _splashLayer && child.activeSelf)
                    child.SetActive(false);
            }
        }

        private void RestoreUiAfterSplash()
        {
            for (var i = 0; i < _splashHidden.Count; i++)
            {
                var entry = _splashHidden[i];
                if (entry.go != null)
                    entry.go.SetActive(entry.active);
            }

            _splashHidden.Clear();
            _splashUiHidden = false;

            // Any rescan/listing/repaint requested while the launch card and
            // intro were covering the UI was deferred: rows created after
            // HideUiForSplash are fresh children and would otherwise show up
            // over the splash logo (especially on external "open with" starts
            // where the clip begins underneath). Rebuild the browser only now
            // that the whole interface is restored together.
            var pending = _splashPendingPath;
            _splashPendingPath = null;
            var relist = _splashPendingRelist;
            _splashPendingRelist = false;
            if (!string.IsNullOrEmpty(pending))
                NavigateTo(pending);
            else if (relist)
                RefreshBrowser();
        }

        private void ResetSplashMaterial()
        {
            if (_splashLogoMaterial == null)
                return;

            _splashLogoMaterial.SetFloat("_Glitch", 0f);
            _splashLogoMaterial.SetFloat("_RgbSplit", 0f);
            _splashLogoMaterial.SetFloat("_Vhs", 0f);
            _splashLogoMaterial.SetFloat("_Pulse", 1f);
        }
    }
}
