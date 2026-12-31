using System.Collections;
using System.Globalization;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace KuruPlayer
{
    public sealed partial class AppUI
    {
        private static readonly string[] AboutLicencePages =
        {
            // Page 1: CyberLink's BSD-3-Clause notice, reproduced in full.
            Join("\n",
                "CYBERLINK FOR JAVA / CYBERGARAGE-UPNP 2.2.0",
                "org.cybergarage.upnp:core and :std, unmodified",
                "https://github.com/cybergarage/cybergarage-upnp",
                "",
                "Copyright (c) 2003-2010, Satoshi Konno",
                "All rights reserved.",
                "",
                "Redistribution and use in source and binary forms, with or",
                "without modification, are permitted provided that the",
                "following conditions are met:",
                "",
                "* Redistributions of source code must retain the above",
                "  copyright notice, this list of conditions and the",
                "  following disclaimer.",
                "* Redistributions in binary form must reproduce the above",
                "  copyright notice, this list of conditions and the",
                "  following disclaimer in the documentation and/or other",
                "  materials provided with the distribution.",
                "* Neither the name of Cyber Garage nor the names of its",
                "  contributors may be used to endorse or promote products",
                "  derived from this software without specific prior written",
                "  permission.",
                "",
                "THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND",
                "CONTRIBUTORS \"AS IS\" AND ANY EXPRESS OR IMPLIED",
                "WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED",
                "WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR",
                "PURPOSE ARE DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT",
                "OWNER OR CONTRIBUTORS BE LIABLE FOR ANY DIRECT, INDIRECT,",
                "INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES",
                "(INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE",
                "GOODS OR SERVICES; LOSS OF USE, DATA, OR PROFITS; OR",
                "BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY THEORY OF",
                "LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT",
                "(INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT",
                "OF THE USE OF THIS SOFTWARE, EVEN IF ADVISED OF THE",
                "POSSIBILITY OF SUCH DAMAGE."),

            // Page 2: MIT-licensed pieces and the Bouncy Castle Licence,
            // whose permission text is worded identically to MIT.
            Join("\n",
                "MIT / BOUNCY CASTLE LICENCES",
                "",
                "ZipDepth depth model",
                "Copyright (c) Fabio Tosi and contributors",
                "https://github.com/fabiotosi92/ZipDepth",
                "",
                "Bouncy Castle Provider 1.75 - Bouncy Castle Licence",
                "Copyright (c) 2000-2023 The Legion of the Bouncy Castle Inc.",
                "https://www.bouncycastle.org/licence",
                "Full text: ThirdParty/BouncyCastle-Licence.txt",
                "",
                "mbassador 1.3.0 - Copyright (c) Benjamin Adams",
                "SLF4J 2.0.9 - Copyright (c) QOS.ch",
                "",
                "Permission is hereby granted, free of charge, to any person",
                "obtaining a copy of this software and associated",
                "documentation files (the \"Software\"), to deal in the",
                "Software without restriction, including without limitation",
                "the rights to use, copy, modify, merge, publish,",
                "distribute, sublicense, and/or sell copies of the Software,",
                "and to permit persons to whom the Software is furnished to",
                "do so, subject to the following conditions:",
                "",
                "The above copyright notice and this permission notice shall",
                "be included in all copies or substantial portions of the",
                "Software.",
                "",
                "THE SOFTWARE IS PROVIDED \"AS IS\", WITHOUT WARRANTY OF ANY",
                "KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE",
                "WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR",
                "PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS",
                "OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR",
                "OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR",
                "OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE",
                "SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE."),

            // Page 3: Apache-2.0 components.
            Join("\n",
                "APACHE LICENSE 2.0 COMPONENTS",
                "",
                "AndroidX Media3 / ExoPlayer 1.7.1",
                "Copyright The Android Open Source Project",
                "https://developer.android.com/jetpack/androidx/releases/media3",
                "",
                "SMBJ 0.13.0 and asn-one 0.6.0",
                "Copyright Hierynomus and contributors",
                "https://github.com/hierynomus/smbj",
                "",
                "TensorFlow Lite and the GPU delegate",
                "Copyright The TensorFlow Authors",
                "https://www.tensorflow.org/lite",
                "",
                "Apache License 2.0 (ZipDepth redistribution notice)",
                "Full text: ThirdParty/Apache-2.0.txt in this app."),

            // Page 4: GPL component, proprietary SDKs and original work.
            Join("\n",
                "GNU GPL v3.0 COMPONENT",
                "",
                "Jellyfin media3-ffmpeg-decoder 1.6.1+1",
                "Copyright Jellyfin contributors",
                "https://github.com/jellyfin/jellyfin-androidx-media",
                "",
                "Licensed under GNU GPL v3.0 (GPL-3.0-only). It bundles",
                "libffmpegJNI.so built from FFmpeg (https://ffmpeg.org);",
                "FFmpeg itself is LGPL-2.1-or-later and is shipped here",
                "inside that GPL-3.0 artifact.",
                "",
                "NextLib media3ext 1.7.1-0.9.0 (FFmpeg video fallback",
                "for VC-1 and AV1 via dav1d; GPL-3.0, https://github.com/anilbeesetti/nextlib)",
                "",
                "FFmpeg 9.1.git multilayer HEVC decoder snapshot",
                "(MV-HEVC both views and HEVC alpha layer) - GPL-3.0,",
                "https://ffmpeg.org / https://github.com/FFmpeg/FFmpeg",
                "Statically linked into libambient_hevc.so (ambient_hevc.cpp).",
                "",
                "dav1d 1.4.3 (AV1 decoder) - BSD-2-Clause",
                "Copyright (c) 2018-2024, VideoLAN and dav1d authors",
                "https://code.videolan.org/videolan/dav1d",
                "",
                "Because these components are GPL-3.0, the application as",
                "distributed is a combined work under GPL-3.0. The complete",
                "corresponding source for Kürü is supplied with the",
                "project and offered with the distributed APK. Full text:",
                "ThirdParty/GPL-3.0.txt; details in",
                "THIRD_PARTY_NOTICES.md (docs/THIRD_PARTY_NOTICES.md).",
                "",
                "OTHER COMPONENTS",
                "",
                "Unity 6, URP, TextMeshPro, Sentis, OpenXR / Meta OpenXR,",
                "Input System, uGUI: Unity Companion / Unity Package",
                "Distribution License; notice:",
                "ThirdParty/Unity-Companion-LICENSE.txt.",
                "Meta XR SDK 207.0.1 (OVRPlugin, OVR Metrics Tool SDK,",
                "fixed foveated rendering XR_FB_foveation, Audio/Interaction",
                "SDK, MR Utility Kit): Meta Platform Technologies / Oculus",
                "SDK License Agreement; notice:",
                "ThirdParty/Meta-XR-SDK-LICENSE.txt.",
                "LiberationSans font: SIL Open Font License 1.1.",
                "Noto Sans CJK JP font: SIL Open Font License 1.1,",
                "Copyright (c) Adobe and Google; full text:",
                "ThirdParty/NotoSansCJKjp-OFL-1.1.txt in this app.",
                "",
                "Kürü original code and artwork:",
                "Copyright (c) 2026 DarikEcle. Distributed under",
                "GPL-3.0 when bundled with the GPL-3.0 component above."),

            // Page 5: MIT-licensed WebDAV client library.
            Join("\n",
                "WEBDAV.CLIENT 2.9.0 - MIT LICENCE",
                "",
                "WebDav.Client (WebDAV .NET client library)",
                "Copyright (c) 2015 Sergey Kazantsev",
                "https://github.com/skazantsev/WebDavClient",
                "",
                "Permission is hereby granted, free of charge, to any",
                "person obtaining a copy of this software and associated",
                "documentation files (the \"Software\"), to deal in the",
                "Software without restriction, including without",
                "limitation the rights to use, copy, modify, merge,",
                "publish, distribute, sublicense, and/or sell copies of",
                "the Software, and to permit persons to whom the Software",
                "is furnished to do so, subject to the following",
                "conditions:",
                "",
                "The above copyright notice and this permission notice",
                "shall be included in all copies or substantial portions",
                "of the Software.",
                "",
                "THE SOFTWARE IS PROVIDED \"AS IS\", WITHOUT WARRANTY OF",
                "ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED",
                "TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A",
                "PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT",
                "SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY",
                "CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION",
                "OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR",
                "IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER",
                "DEALINGS IN THE SOFTWARE.",
                "",
                "Full text: ThirdParty/WebDav.Client-MIT.txt in this app."),

            // Page 6: speech recognition (Vosk and TinyASR) and JNA.
            Join("\n",
                "VOSK 0.3.75 - APACHE LICENSE 2.0",
                "",
                "Vosk Android API (com.alphacephei:vosk-android:0.3.75)",
                "Copyright (c) Alpha Cephei Inc.",
                "https://github.com/alphacep/vosk-api",
                "Vosk speech models are downloaded on demand from the Internet.",
                "Licensed under the Apache License, Version 2.0.",
                "Full text: ThirdParty/Apache-2.0.txt in this app.",
                "",
                "JNA 5.18.1 (net.java.dev.jna:jna, bundled with Vosk)",
                "Copyright (c) 2007 Timothy Wall and contributors.",
                "Dual-licensed under LGPL-2.1-or-later and Apache-2.0;",
                "Kürü uses it under the LGPL-2.1-or-later terms.",
                "Full texts: ThirdParty/LGPL-2.1.txt and",
                "ThirdParty/Apache-2.0.txt in this app.",
                "",
                "TINYASR - GNU GPL-3.0-OR-LATER",
                "TinyASR speech recognition library and quantized models",
                "https://github.com/dkaraush/tinyasr (commit 39021c53)",
                "Bundled: en-ru-uk.tzf.gz, silero_vad.onnx, tinylid.bin, tinypar.tpar;",
                "extra language packs are downloaded on demand.",
                "Silero VAD is MIT, Copyright (c) Silero Team",
                "https://github.com/snakers4/silero-vad; full text:",
                "ThirdParty/MIT.txt in this app."),

            // Page 7: offline translation stack for auto subtitles.
            Join("\n",
                "TRANSLATE-KIT 0.5.1 - APACHE LICENSE 2.0",
                "",
                "DuckDuckGo translate-kit (Bergamot / Marian NMT engine wrapper)",
                "https://github.com/duckduckgo/translate-kit",
                "Licensed under the Apache License, Version 2.0.",
                "Full text: ThirdParty/Apache-2.0.txt in this app.",
                "",
                "FIREFOX TRANSLATIONS MODELS - MPL-2.0",
                "Mozilla Bergamot int8 student models (en<->ru/es/fr/it/pt/ja)",
                "Downloaded on demand from Firefox Remote Settings.",
                "https://github.com/mozilla/firefox-translations-models",
                "Licensed under the Mozilla Public License 2.0.",
                "https://www.mozilla.org/MPL/2.0/",
                "Full text: ThirdParty/MPL-2.0.txt in this app.",
                "",
                "KOTLIN STDLIB 2.0.21 - APACHE LICENSE 2.0",
                "Copyright (c) JetBrains s.r.o.",
                "Full text: ThirdParty/Apache-2.0.txt in this app."),

            // Page 8: SSH / SFTP engine and the bundled console fonts.
            Join("\n",
                "JSCH 2.28.10 (mwiede fork) - REVISED BSD LICENCE",
                "",
                "com.github.mwiede:jsch - SSH2 / SFTP client for Java",
                "Copyright (c) 2002-2018 ymnk, JCraft, Inc. and contributors",
                "https://github.com/mwiede/jsch",
                "Licensed under the Revised BSD licence (jBCrypt part: ISC).",
                "Full text: ThirdParty/JSch-RevisedBSD.txt in this app.",
                "",
                "FIRA CODE - SIL OPEN FONT LICENSE 1.1",
                "Copyright 2014-2020 The Fira Code Project Authors",
                "https://github.com/tonsky/FiraCode",
                "Bundled as FiraCode-Regular.ttf (console code and output).",
                "Full text: ThirdParty/FiraCode-OFL-1.1.txt in this app.",
                "",
                "ORBITRON - SIL OPEN FONT LICENSE 1.1",
                "Copyright 2018 The Orbitron Project Authors",
                "https://github.com/theleagueof/orbitron",
                "Bundled as Orbitron-Bold.ttf (SSH window headings and buttons).",
                "Full text: ThirdParty/Orbitron-OFL-1.1.txt in this app.",
                "",
                "NOTO SANS CJK JP - SIL OPEN FONT LICENSE 1.1",
                "Copyright (c) 2014-2021 Adobe (http://www.adobe.com/) and",
                "Google Inc., Noto Sans CJK JP Regular (Japanese UI text).",
                "https://github.com/notofonts/noto-cjk",
                "Full text: ThirdParty/NotoSansCJKjp-OFL-1.1.txt in this app.")
        };

        private static string Join(string separator, params string[] lines)
        {
            return string.Join(separator, lines);
        }

        /// <summary>About card: neon wordmark, feature list, credits and the
        /// paged third-party licence notices.</summary>
        private void BuildAboutPanel(RectTransform root)
        {
            var go = new GameObject("AboutTab", typeof(RectTransform), typeof(Image));
            go.transform.SetParent(root, false);
            var panel = (RectTransform)go.transform;
            // Standalone centered window (not a wing over 2D-3D TWEAKS).
            PlaceTopLeft(panel, (CanvasWidth - 520f) * 0.5f, (CanvasHeight - 696f) * 0.5f, 520f, 696f);
            StylePanel(go, PanelFill, 16f);
            var aboutRim = go.transform.Find("Rim") != null
                ? go.transform.Find("Rim").GetComponent<Image>()
                : null;
            if (aboutRim != null)
                aboutRim.color = new Color(1f, 0.58f, 0.05f, 1f);

            // ---- main page ----
            var mainGo = new GameObject("AboutMain", typeof(RectTransform));
            mainGo.transform.SetParent(panel, false);
            var main = (RectTransform)mainGo.transform;
            Stretch(main);
            _aboutMain = mainGo;

            var title = CreateText(main, "AboutTitle", "ABOUT", 24,
                TextAlignmentOptions.Left, HeaderColor);
            PlaceTopLeft(title.rectTransform, 20f, 14f, 300f, 34f);

            CreateButton(main, "AboutClose", "Close", 390f, 14f, 110f, 30f,
                () => SetAbout(false), RowFill, 14f);

            var build = CreateText(main, "AboutBuild", BuildTag, 15,
                TextAlignmentOptions.Right, Dim);
            PlaceTopLeft(build.rectTransform, 248f, 18f, 134f, 24f);

            CreateGradientBar(main, "AboutGlow", 20f, 130f, 480f, 3f);

            const float logoWidth = 240f;
            const float logoHeight = logoWidth * 456f / 1024f;
            _aboutLogo = CreateLogo(main, "AboutLogo", (520f - logoWidth) * 0.5f, 29.4f,
                logoHeight);

            if (_aboutLogo != null)
            {
                _aboutLogoHome = _aboutLogo.rectTransform.anchoredPosition;

                // Same neon wordmark as the launch card, animation included.
                // A dedicated material keeps the About glitch from touching
                // the steady chrome logo.
                _aboutLogoMaterial = CreateGlowLogoMaterial();
                if (_aboutLogoMaterial != null)
                {
                    // The glow belongs to the startup splash only; the
                    // interface and About wordmarks stay flat.
                    _aboutLogoMaterial.SetFloat("_GlowStrength", 0f);
                    _aboutLogo.material = _aboutLogoMaterial;
                }
            }

            var tagline = CreateText(main, "AboutTagline", "VR video player *beta", 18,
                TextAlignmentOptions.Left, TextDim);
            PlaceTopLeft(tagline.rectTransform, 20f, 132.5f, 480f, 26f);

            // Same size and colour as the "VR video player *beta" line, placed
            // directly underneath it.
            var author = CreateText(main, "AboutAuthor", "DarikEcle", 18,
                TextAlignmentOptions.Left, TextDim);
            PlaceTopLeft(author.rectTransform, 20f, 158.5f, 480f, 24f);

            CreateImage(main, "AboutDivider", new Color(1f, 1f, 1f, 0.10f),
                20f, 219.6f, 480f, 1f);

            var featuresHeader = CreateText(main, "AboutFeatures", "WHAT'S INSIDE", 13,
                TextAlignmentOptions.Left, HeaderColor);
            PlaceTopLeft(featuresHeader.rectTransform, 20f, 229.7f, 300f, 20f);

            var features = CreateText(main, "AboutFeatureList",
                "-  180 / 360 VR and flat playback\n" +
                "-  AC-3, E-AC-3 and Atmos via FFmpeg\n" +
                "-  Neural, motion and hybrid flow depth\n" +
                "-  Curved screen, edge fade, auto crop",
                15, TextAlignmentOptions.TopLeft, TextDim);
            features.textWrappingMode = TextWrappingModes.Normal;
            PlaceTopLeft(features.rectTransform, 20f, 253.7f, 480f, 100f);

            CreateImage(main, "AboutDivider2", new Color(1f, 1f, 1f, 0.10f),
                20f, 357.7f, 480f, 1f);

            var creditsHeader = CreateText(main, "AboutCredits", "THIRD-PARTY", 13,
                TextAlignmentOptions.Left, HeaderColor);
            PlaceTopLeft(creditsHeader.rectTransform, 20f, 369.7f, 300f, 20f);

            var credits = CreateText(main, "AboutCreditsList",
                "CyberLink UPnP 2.2.0 — BSD-3-Clause\n" +
                "SMBJ, Media3, TensorFlow Lite, Vosk — Apache-2.0\n" +
                "JNA — LGPL-2.1 or later · Jellyfin FFmpeg — GPL-3.0\n" +
                "TinyASR — GPL-3.0-or-later · Silero VAD — MIT\n" +
                "translate-kit — Apache-2.0 · Mozilla models — MPL-2.0\n" +
                "ZipDepth — MIT · Bouncy Castle — Bouncy Castle Licence\n" +
                "WebDav.Client 2.9.0 — MIT\n" +
                "Unity, Meta XR SDK — proprietary licences",
                12, TextAlignmentOptions.TopLeft, TextDim);
            credits.textWrappingMode = TextWrappingModes.Normal;
            PlaceTopLeft(credits.rectTransform, 20f, 391.7f, 480f, 108f);

            CreateImage(main, "AboutDivider3", new Color(1f, 1f, 1f, 0.10f),
                20f, 495.7f, 480f, 1f);

            CreateButton(main, "AboutLicencesBtn", "Licences & credits",
                20f, 534f, 160f, 34f, () => ShowAboutLicences(true), RowFill, 12.5f);
            CreateButton(main, "AboutResetBtn", "Reset settings...",
                188f, 534f, 150f, 34f, OpenResetPanel, RowFill, 12.5f);
            CreateButton(main, "AboutUpdatesBtn", "Updates...",
                346f, 534f, 154f, 34f, () => ShowAboutUpdates(true), RowFill, 12.5f);

            var copyright = CreateText(main, "AboutCopyright",
                "© 2026 DarikEcle · Kürü", 12, TextAlignmentOptions.Left, Dim);
            PlaceTopLeft(copyright.rectTransform, 20f, 578f, 320f, 22f);

            var sourceNote = CreateText(main, "AboutSourceNote",
                "GPL-3.0: complete corresponding source is provided with the " +
                "project. Third-party notices are also in " +
                "docs/THIRD_PARTY_NOTICES.md and ThirdParty/ inside the app.",
                10, TextAlignmentOptions.TopLeft, Dim);
            sourceNote.textWrappingMode = TextWrappingModes.Normal;
            PlaceTopLeft(sourceNote.rectTransform, 20f, 606f, 480f, 44f);

            // ---- paged licence view ----
            var licenceGo = new GameObject("AboutLicences", typeof(RectTransform));
            licenceGo.transform.SetParent(panel, false);
            var licence = (RectTransform)licenceGo.transform;
            Stretch(licence);
            _aboutLicenses = licenceGo;

            var licenceTitle = CreateText(licence, "LicencesTitle", "LICENCES", 24,
                TextAlignmentOptions.Left, HeaderColor);
            PlaceTopLeft(licenceTitle.rectTransform, 20f, 14f, 300f, 34f);

            CreateButton(licence, "LicencesBack", "< Back", 390f, 14f, 110f, 30f,
                () => ShowAboutLicences(false), RowFill, 14f);

            CreateGradientBar(licence, "LicencesGlow", 20f, 50f, 480f, 2f);

            _aboutLicenseBody = CreateText(licence, "LicenceBody", "", 10.5f,
                TextAlignmentOptions.TopLeft, TextDim);
            _aboutLicenseBody.textWrappingMode = TextWrappingModes.Normal;
            _aboutLicenseBody.overflowMode = TextOverflowModes.Overflow;
            _aboutLicenseBody.enableAutoSizing = true;
            _aboutLicenseBody.fontSizeMin = 7.5f;
            _aboutLicenseBody.fontSizeMax = 10.5f;
            PlaceTopLeft(_aboutLicenseBody.rectTransform, 20f, 60f, 480f, 548f);

            CreateButton(licence, "LicencePrev", "< Prev", 20f, 620f, 110f, 30f,
                () => StepAboutLicencePage(-1), RowFill, 13f);

            _aboutLicensePageLabel = CreateText(licence, "LicencePage", "1 / 6", 12,
                TextAlignmentOptions.Center, TextDim);
            PlaceTopLeft(_aboutLicensePageLabel.rectTransform, 150f, 624f, 220f, 22f);

            CreateButton(licence, "LicenceNext", "Next >", 390f, 620f, 110f, 30f,
                () => StepAboutLicencePage(1), RowFill, 13f);

            var licenceFooter = CreateText(licence, "LicenceFooter",
                "Full texts: ThirdParty/ inside the app and docs/THIRD_PARTY_NOTICES.md",
                9, TextAlignmentOptions.Center, Dim);
            PlaceTopLeft(licenceFooter.rectTransform, 20f, 658f, 480f, 20f);

            licenceGo.SetActive(false);

            BuildAboutUpdatesPage(panel);

            _aboutPanel = go;
            go.SetActive(false);

            RefreshAboutLicencePage();
        }

        private void ShowAboutLicences(bool open)
        {
            if (_aboutMain == null || _aboutLicenses == null)
                return;

            _aboutMain.SetActive(!open);
            _aboutLicenses.SetActive(open);
            if (_aboutUpdates != null)
                _aboutUpdates.SetActive(false);

            if (open)
            {
                _aboutLicensePage = 0;
                RefreshAboutLicencePage();
                StopAboutLogoAnimation();
            }
            else if (_aboutPanel != null && _aboutPanel.activeInHierarchy)
            {
                StartAboutLogoAnimation();
            }
        }

        /// <summary>
        /// Replays the launch-card wordmark burst while the About page is
        /// open: a hard glitch on arrival, then two short re-tears, on a
        /// slow loop with the same mains-hum pulse as the splash.
        /// </summary>
        private void StartAboutLogoAnimation()
        {
            if (_aboutLogo == null || _aboutLogoMaterial == null)
                return;

            if (_aboutLogoAnim == null)
                _aboutLogoAnim = StartCoroutine(AnimateAboutLogo());
        }

        private void StopAboutLogoAnimation()
        {
            if (_aboutLogoAnim != null)
            {
                StopCoroutine(_aboutLogoAnim);
                _aboutLogoAnim = null;
            }

            if (_aboutLogoMaterial != null)
            {
                _aboutLogoMaterial.SetFloat("_Glitch", 0f);
                _aboutLogoMaterial.SetFloat("_RgbSplit", 0f);
                _aboutLogoMaterial.SetFloat("_Vhs", 0f);
                _aboutLogoMaterial.SetFloat("_Pulse", 1f);
            }

            if (_aboutLogo != null)
                _aboutLogo.rectTransform.anchoredPosition = _aboutLogoHome;
        }

        private Vector2 _aboutLogoHome;
        private int _aboutLogoTick = -1;

        private IEnumerator AnimateAboutLogo()
        {
            var rect = _aboutLogo != null ? _aboutLogo.rectTransform : null;
            if (rect == null)
                yield break;

            if (_aboutLogoHome == Vector2.zero)
                _aboutLogoHome = rect.anchoredPosition;

            var startedAt = Time.realtimeSinceStartup;

            while (_aboutLogo != null && _aboutLogoMaterial != null &&
                   _aboutMain != null && _aboutMain.activeInHierarchy)
            {
                var elapsed = Time.realtimeSinceStartup - startedAt;
                var phase = elapsed % 3.8f;

                // Same envelope shape as the splash: one hard burst, then two
                // shorter re-tears while the sign "warms up".
                var glitch = 0f;
                if (phase < 0.65f)
                    glitch = Mathf.Lerp(0.85f, 0.12f, phase / 0.65f);
                else if (phase >= 1.55f && phase < 1.67f)
                    glitch = 0.55f;
                else if (phase >= 2.55f && phase < 2.63f)
                    glitch = 0.38f;

                var tick = Mathf.FloorToInt(elapsed * 24f);
                if (tick != _aboutLogoTick)
                {
                    _aboutLogoTick = tick;
                    _aboutLogoMaterial.SetFloat("_GlitchSeed", tick * 0.731f);
                    _aboutLogoMaterial.SetFloat("_VhsSeed", tick * 0.731f);
                }

                _aboutLogoMaterial.SetFloat("_Glitch", glitch);
                _aboutLogoMaterial.SetFloat("_RgbSplit", glitch * 0.014f);
                _aboutLogoMaterial.SetFloat("_Pulse",
                    1f + Mathf.Sin(elapsed * 9.5f) * 0.035f);
                // The tape layer runs continuously on the About card too.
                _aboutLogoMaterial.SetFloat("_Vhs", Mathf.Clamp01(0.35f + glitch * 0.65f));

                if (glitch > 0.18f)
                {
                    var dx = (Mathf.PerlinNoise(elapsed * 71f, 0.37f) * 2f - 1f) * 7f * glitch;
                    var dy = (Mathf.PerlinNoise(0.61f, elapsed * 83f) * 2f - 1f) * 2.5f * glitch;
                    rect.anchoredPosition = _aboutLogoHome + new Vector2(dx, dy);
                }
                else rect.anchoredPosition = _aboutLogoHome;

                yield return null;
            }

            _aboutLogoAnim = null;
        }

        private void StepAboutLicencePage(int delta)
        {
            var count = AboutLicencePages.Length;
            if (count == 0)
                return;

            _aboutLicensePage = (_aboutLicensePage + delta + count) % count;
            RefreshAboutLicencePage();
        }

        private void RefreshAboutLicencePage()
        {
            if (_aboutLicenseBody == null)
                return;

            var count = AboutLicencePages.Length;
            if (count == 0)
                return;

            _aboutLicensePage = Mathf.Clamp(_aboutLicensePage, 0, count - 1);
            _aboutLicenseBody.text = AboutLicencePages[_aboutLicensePage];

            if (_aboutLicensePageLabel != null)
                _aboutLicensePageLabel.text =
                    (_aboutLicensePage + 1).ToString(CultureInfo.InvariantCulture) +
                    " / " + count.ToString(CultureInfo.InvariantCulture);
        }
    }
}
