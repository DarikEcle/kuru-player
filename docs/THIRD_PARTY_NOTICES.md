# Third-party notices

**Kürü** (project directory `kuru-player`, author DarikEcle) is free and open
source software distributed under the **GNU General Public License v3.0**
(`LICENSE`). This file lists the third-party components bundled in the APK,
their copyright holders, licences and source links. It exists because the APK
bundles native binaries whose licences require attribution and, for GPL
components, a corresponding-source offer.

Full licence texts are bundled in `app/Assets/StreamingAssets/ThirdParty/`
(and mirrored in `docs/licenses/`); a summary is shown on the in-app
About → Licences pages.

## Summary of the GPL-3.0 combined work

Kürü as distributed in the APK is a combined work under **GPL-3.0** because it
bundles GPL-3.0 components: Jellyfin `media3-ffmpeg-decoder` 1.6.1+1,
NextLib `media3ext` 1.7.1-0.9.0, an FFmpeg 9.1.git snapshot built with
`--enable-gpl --enable-version3` (`libambient_hevc.so`), and TinyASR
(`libtinyasr_bridge.so` and the bundled speech models). The complete
corresponding source of Kürü's own code is published in the same repository
under `kuru-player`; the upstream corresponding sources are available at the
links listed below. Nothing in the Kürü licence removes or restricts the
rights granted by GPL-3.0.

## AndroidX Media3 (ExoPlayer) 1.7.1

- `androidx.media3:media3-exoplayer`, `media3-decoder`, `media3-common`, …
- Copyright The Android Open Source Project.
- Licensed under the **Apache License, Version 2.0**.
- <https://developer.android.com/jetpack/androidx/releases/media3>
- Bundled into the app as DEX classes (not re-linked against Unity).

## Jellyfin `org.jellyfin.media3:media3-ffmpeg-decoder` 1.6.1+1

- `org.jellyfin.media3:media3-ffmpeg-decoder`, artifact "Jellyfin AndroidX
  Media3 libraries - media3-ffmpeg-decoder".
- Copyright Jellyfin contributors; see
  <https://github.com/jellyfin/jellyfin-androidx-media>.
- Licensed under the **GNU General Public License v3.0** (`GPL-3.0-only`),
  see <https://www.gnu.org/licenses/gpl-3.0.txt>.
- It bundles `lib/arm64-v8a/libffmpegJNI.so`, a Media3 FFmpeg extension built
  against **FFmpeg** (native `ac3_decoder` / `eac3_decoder` are enabled, which
  is what makes Dolby Digital / Dolby Digital Plus / Dolby Atmos-JOC audio
  work). FFmpeg itself is licensed under **LGPL-2.1-or-later**; the Jellyfin
  build ships it inside the GPL-3.0 artifact. See <https://ffmpeg.org/legal.html>.
- Declared in `app/Assets/Plugins/Android/mainTemplate.gradle`.

### Licensing implications of the GPLv3 component

`media3-ffmpeg-decoder` (and the FFmpeg binary inside it) is distributed under
GPL-3.0. Bundling it in the APK means **this application, as distributed, is a
combined work under GPL-3.0**: corresponding source of Kürü and of the
library must be offered to recipients, and the app must retain the copyright
and license notices (these files, and the notices inside `libffmpegJNI.so`).
Kürü's own sources are provided with this project. Nothing in this
project removes or restricts those rights. If GPL-3.0 for the whole app is not
acceptable, replace `org.jellyfin.media3:media3-ffmpeg-decoder` with an
Apache-2.0 Media3 FFmpeg extension (or Android `MediaCodec` only) — see
`app/Assets/Plugins/Android/mainTemplate.gradle`. FFmpeg's own licensing
depends on which components are compiled in; Jellyfin's published artifact is
GPL-3.0, which is what this project uses.

## Unity engine and packages

Unity 6 (Unity 6000.6.6f1), Unity Universal Render Pipeline 17.6.0,
TextMeshPro, Unity XR / OpenXR 1.18.0, Unity XR Meta OpenXR 2.6.1, Unity
Sentis 2.1.3, Input System 1.20.0, uGUI 2.6.0 and related Unity packages are
copyright Unity Technologies / Unity Technologies ApS. They are licensed
under the Unity Companion License
(<https://unity3d.com/legal/licenses/unity_companion_license>) or the Unity
Package Distribution License
(<https://unity3d.com/legal/licenses/Unity_Package_Distribution_License>)
as stated in each package's `LICENSE.md`. Bundled notice:
`ThirdParty/Unity-Companion-LICENSE.txt`.

## Meta XR SDK 207.0.1 (OVRPlugin, OVR Metrics Tool SDK, fixed foveated rendering)

`com.meta.xr.sdk.all` 207.0.1 and its modules (core, audio, interaction,
platform, voice, haptics, MR Utility Kit), copyright Meta Platforms, Inc.
and affiliates / Meta Platform Technologies, LLC, are licensed under the
Oculus SDK License Agreement / Meta Platform Technologies SDK License
Agreement (<https://developers.meta.com/horizon/licenses/oculussdk/>).
Bundled native components include `libOVRPlugin.so`, `libOVRMetricsTool.so`
(OVR Metrics Tool SDK — GPU frame timing and load readout in the HUD and
load guard), `libMetaXRAudioUnity.so`, `libInteractionSdk.so`,
`libmrutilitykitshared.so`, `libovrplatformloader.so` and related libraries.
Fixed foveated rendering (`OVRManager.foveatedRenderingLevel`, OpenXR
`XR_FB_foveation`, `XR_FB_foveation_configuration`,
`XR_FB_foveation_vulkan`) is provided through the Meta XR SDK together with
Unity OpenXR / Meta OpenXR runtime extensions. Bundled notice:
`ThirdParty/Meta-XR-SDK-LICENSE.txt`.

## Other bundled libraries

TensorFlow Lite (Apache-2.0) with `zipdepth_base_gpu_512x288_fp16`,
`zipdepth_base_npu_512x288_int8` and `zipdepth_base_npu_512x288_fp16_v3`
(MIT, ZipDepth by Fabio Tosi; see the models' `provenance.json` in the APK),
`depth_anything_v2_small` (Apache-2.0, Depth Anything V2, when that backend
is selected). Their own license files ship inside the APK / package caches
and are unaffected by this notice.

License texts are bundled in `app/Assets/StreamingAssets/ThirdParty/` and are
shown on the About window's Licences page. A copy of this notice is shipped as
`THIRD_PARTY_NOTICES.md` next to the APK.

## Bundled fonts

- **Fira Code** (`FiraCode-Regular.ttf`), Copyright 2014-2020 The Fira Code
  Project Authors, <https://github.com/tonsky/FiraCode>; and **Orbitron**
  (`Orbitron-Bold.ttf`), Copyright 2018 The Orbitron Project Authors,
  <https://github.com/theleagueof/orbitron>. Both are static instances built
  from the upstream variable fonts and are licensed under the **SIL Open Font
  License 1.1** (`ThirdParty/FiraCode-OFL-1.1.txt`,
  `ThirdParty/Orbitron-OFL-1.1.txt`).
- **Liberation Sans** (`app/Assets/TextMesh Pro/Fonts/LiberationSans.ttf`,
  UI text; TextMesh Pro bundle), Copyright 2012 Red Hat, Inc. / Google,
  licensed under the **SIL Open Font License 1.1**
  (`ThirdParty/LiberationSans-OFL-1.1.txt`).
- **Noto Sans CJK JP** (`app/Assets/Resources/NotoSansCJKjp-Regular.otf`,
  used for Japanese UI text), Copyright 2014-2021 Adobe
  (<http://www.adobe.com/>) and Google, licensed under the **SIL Open Font
  License 1.1**. OFL text: `ThirdParty/NotoSansCJKjp-OFL-1.1.txt`.

## SMBJ 0.13.0

- `com.hierynomus:smbj` ("SMBJ"), plus runtime dependencies
  `com.hierynomus:asn-one`, `net.engio:mbassador`,
  `org.bouncycastle:bcprov-jdk18on`, `org.slf4j:slf4j-api`.
- Copyright Hierynomus and contributors; licensed under the
  **Apache License, Version 2.0**. <https://github.com/hierynomus/smbj>
- Bundled into the app as DEX classes. No SMBJ code is modified.
- Bouncy Castle Provider 1.75 is under the **Bouncy Castle Licence**
  (MIT-style); full text: `ThirdParty/BouncyCastle-Licence.txt`.

## JSch 2.28.10, mwiede fork (SSH / SFTP)

- `com.github.mwiede:jsch:2.28.10`, unmodified, pure Java; wrapped by
  `AmbientSsh`, `AmbientSftpStream` and `AmbientSshVault` (original code).
- Copyright (c) 2002-2018 ymnk, JCraft, Inc. and contributors;
  **Revised BSD** licence (the bundled jBCrypt part is ISC).
  <https://github.com/mwiede/jsch>
- Bundled into the app as DEX classes via `mainTemplate.gradle`. Full text:
  `ThirdParty/JSch-RevisedBSD.txt`.

## Fonts: Fira Code, Orbitron (SIL OFL 1.1)

- `FiraCode-Regular.ttf` (console code/output), Copyright 2014-2020 The Fira
  Code Project Authors, <https://github.com/tonsky/FiraCode>; and
  `Orbitron-Bold.ttf` (SSH headings/buttons), Copyright 2018 The Orbitron
  Project Authors, <https://github.com/theleagueof/orbitron>. Both are
  static instances built from the upstream variable fonts and are licensed
  under the **SIL Open Font License 1.1** (full texts:
  `ThirdParty/FiraCode-OFL-1.1.txt`, `ThirdParty/Orbitron-OFL-1.1.txt`).
## CyberLink for Java / cybergarage-upnp 2.2.0 (DLNA / UPnP renderer)

- Maven org.cybergarage.upnp:core, org.cybergarage.upnp:std, pinned 2.2.0.
  Unmodified library; wrapped by AmbientDlnaRenderer, no CyberLink source is patched.
  Source: <https://github.com/cybergarage/cybergarage-upnp>
- Copyright (c) 2003-2010, Satoshi Konno. All rights reserved.
- **BSD-3-Clause** license. Redistribution and use in source and binary forms,
  with or without modification, are permitted provided that:
  1. source redistributions retain the above copyright notice, this list of
     conditions and the following disclaimer;
  2. binary redistributions reproduce the above copyright notice, this list of
     conditions and the following disclaimer in documentation and/or other
     materials provided with the distribution;
  3. neither the name of Cyber Garage nor contributors may be used to endorse
     or promote derived products without specific prior written permission.
- **Disclaimer:** copyright holders and contributors are not liable for any
  direct, indirect, incidental, special, exemplary, or consequential damages
  (including loss of use, data, or profits; or business interruption), however
  caused and on any theory of liability, whether in contract, strict liability,
  or tort, arising in any way out of use of this software, even if advised of
  the possibility of such damage.

## WebDav.Client 2.9.0 (WebDAV client)

- NuGet package `WebDav.Client` 2.9.0, assembly `lib/netstandard2.0/WebDav.Client.dll`,
  unmodified; wrapped by `WebDavFs.cs`, no library source is patched.
- Copyright (c) 2015 Sergey Kazantsev. <https://github.com/skazantsev/WebDavClient>
- **MIT License.** Permission is hereby granted, free of charge, to any person
  obtaining a copy of this software and associated documentation files (the
  "Software"), to deal in the Software without restriction, including without
  limitation the rights to use, copy, modify, merge, publish, distribute,
  sublicense, and/or sell copies of the Software, and to permit persons to whom
  the Software is furnished to do so, subject to the following conditions: the
  above copyright notice and this permission notice shall be included in all
  copies or substantial portions of the Software.
- **Disclaimer:** THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY
  KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF
  MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO
  EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES
  OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE,
  ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER
  DEALINGS IN THE SOFTWARE.
- Full text: `ThirdParty/WebDav.Client-MIT.txt` (also in
  `app/Assets/StreamingAssets/ThirdParty/`), shown on the About window's
  Licences page.

## Vosk Android API 0.3.75 and vosk-model-small-ru-0.22 (offline speech recognition)

- Maven `com.alphacephei:vosk-android:0.3.75`, unmodified; wrapped by
  `AmbientVoiceInput.java` and `VoiceInputBridge.cs`. The Russian model
  `vosk-model-small-ru-0.22` is bundled in `StreamingAssets` and unpacked
  on first use.
- Copyright (c) Alpha Cephei Inc. <https://github.com/alphacep/vosk-api>
  and <https://alphacephei.com/vosk/models>.
- **Apache License, Version 2.0**. Full text:
  `ThirdParty/Apache-2.0.txt` (also in `app/Assets/StreamingAssets/ThirdParty/`).
- Bundles `libvosk.so` and the JNA dependency below.

## altc264 0.1.1 (H.264 MVC decoder)

- `third_party/altc264` (Rust crates `altc264` and `altc264-capi`, vendored
  source, trimmed workspace), built as `lib/arm64-v8a/libaltc264.so`.
- Used by `AmbientMvcPlayer` / `libambient_mvc.so` for software H.264
  Multiview Coding (Blu-ray 3D MVC / SSIF and MVC MKV) decoding.
- Copyright (c) 2026 ALT C TECHNOLOGY PTY LTD.
  <https://github.com/ALT-C-TECHNOLOGY/altc264>
- Licensed under the **MIT License**. Full license text:
  `third_party/altc264/LICENSE`.

## dav1d 1.4.3 (AV1 software decoder)

- Source: <https://code.videolan.org/videolan/dav1d>, tag `1.4.3`, built for
  Android arm64 and statically linked into `lib/arm64-v8a/libavcodec.so`
  (NextLib FFmpeg, `--enable-libdav1d --enable-decoder=libdav1d`) as the
  software fallback when the hardware AV1 decoder is unavailable or fails.
- Copyright (c) 2018-2024, VideoLAN and dav1d authors. All rights reserved.
- Licensed under the **BSD-2-Clause License**. Full text: `ThirdParty/dav1d-COPYING`
  (also in `app/Assets/StreamingAssets/ThirdParty/`).

## JNA 5.18.1 (Java Native Access)

- Maven `net.java.dev.jna:jna:5.18.1` (AAR), pulled transitively by
  `vosk-android`, unmodified. Ships `libjnidispatch.so` for each ABI.
- Copyright (c) 2007 Timothy Wall and contributors.
  <https://github.com/java-native-access/jna>
- Dual-licensed under **LGPL-2.1-or-later** and **Apache-2.0**; Kürü uses it
  under the LGPL-2.1-or-later terms.
  <https://www.gnu.org/licenses/old-licenses/lgpl-2.1.html>. The LGPL-2.1
  text is bundled as `ThirdParty/LGPL-2.1.txt` (alongside the Apache-2.0
  text, `ThirdParty/Apache-2.0.txt`).

## FFmpeg 9.1.git snapshot (multilayer HEVC decoder)

- Source: <https://github.com/FFmpeg/FFmpeg> (master snapshot, commit
  `65a7c554fe200af5911f90c19c1ee06717434cf1`, 2026-12-26), built for Android
  arm64 with `--disable-everything --enable-avcodec --enable-avutil
  --enable-decoder=hevc --enable-parser=hevc --enable-version3 --enable-gpl
  --disable-shared --enable-static --enable-pic` and statically linked into
  `app/Assets/Plugins/Android/arm64-v8a/libambient_hevc.so` by
  `tools/build_native_hevc.py` (`app/native/ambient_hevc.cpp`).
- Used by `AmbientHevcLayerPlayer` for HEVC alpha-layer streams (YUVA output,
  real transparency) and MV-HEVC two-view streams (both views, packed SBS).
  It uses the FFmpeg multilayer HEVC decoder (`view_ids=-1` for MV-HEVC and
  the automatic alpha-layer path for HEVC alpha).
- Licensed under the **GNU General Public License v3.0 or later**
  (`GPL-3.0-or-later`, FFmpeg built with `--enable-version3 --enable-gpl`).
  Full text: `ThirdParty/GPL-3.0.txt`. FFmpeg is patent-encumbered (HEVC
  pools such as Access Advance / Via LA); this notice is a copyright licence
  only, not a patent licence.

## NextLib media3ext 1.7.1-0.9.0 (FFmpeg video fallback)

- `io.github.anilbeesetti.nextlib:media3ext:1.7.1-0.9.0` /
  `nextlib-video.jar` and native libraries `libavcodec.so`, `libavutil.so`,
  `libswresample.so`, `libswscale.so`, `libmedia3ext.so` (under
  `app/Assets/Plugins/Android/arm64-v8a/`).
- Copyright NextLib contributors. Source:
  <https://github.com/anilbeesetti/nextlib>.
- Licensed under **GPL-3.0** (`GPL-3.0-only`/`GPL-3.0-or-later`, see the
  upstream repository). Used for the software video fallback (VC-1 and AV1
  via the bundled dav1d decoder). Modified: `FfmpegLibrary.class` in
  `nextlib-video.jar` adds the missing `video/wvc1` and `video/x-ms-wmv`
  MIME mappings. `video/wvc1` maps to `"h264"` because the bundled
  `libavcodec.so` registers its VC-1 decoder (`ff_vc1_decoder`) in
  `codec_list` under the name `"h264"` (no decoder named `"vc1"` exists);
  `video/x-ms-wmv` maps to `"wmv3"`. The modified source is in
  `tools/nextlib-vc1/` (GPL-3.0).
- Bundled FFmpeg libraries are built from FFmpeg
  (<https://ffmpeg.org/legal.html>) and include the dav1d 1.4.3 decoder
  (BSD-2-Clause, see above).

## TinyASR speech recognition and bundled models (GPL-3.0-or-later)

- TinyASR library, native bridge `lib/arm64-v8a/libtinyasr_bridge.so`, and
  bundled model files `app/Assets/StreamingAssets/tinyasr/en-ru-uk.tzf.gz`,
  `tinylid.bin.gz`, `tinypar.tpar.gz`.
- Source: <https://github.com/dkaraush/tinyasr>, commit `39021c53`.
- Copyright TinyASR contributors. Licensed under **GNU GPL v3.0 or later**
  (`GPL-3.0-or-later`); full text: `ThirdParty/GPL-3.0.txt`. Additional
  language packs are downloaded on demand from the same upstream project and
  remain under the same licence.
- Bundled **Silero VAD** model (`silero_vad.onnx.gz`): Copyright (c) Silero
  Team, licensed under the **MIT License**
  (<https://github.com/snakers4/silero-vad>); full MIT text:
  `ThirdParty/MIT.txt`.

## DuckDuckGo translate-kit 0.5.1 and Kotlin runtime (offline translation)

- `com.duckduckgo.translatekit:translate-kit-android:0.5.1`, bundled as
  `app/Assets/Plugins/Android/translate-kit-classes.jar` and
  `lib/arm64-v8a/libtranslate-kit.so` (Bergamot / Marian NMT engine wrapper).
- Source: <https://github.com/duckduckgo/translate-kit>. Copyright DuckDuckGo.
- Licensed under the **Apache License, Version 2.0**
  (`ThirdParty/Apache-2.0.txt`).
- Runtime dependencies: **Kotlin stdlib 2.0.21** (Copyright (c) JetBrains
  s.r.o., Apache-2.0) and `kotlinx-coroutines-core`/`-android` (Copyright
  JetBrains s.r.o., Apache-2.0).

## Mozilla Firefox Translations models (MPL-2.0)

- Bundled model files under `app/Assets/StreamingAssets/translate/en-ru/`
  (`model.enru.intgemm.alphas.bin`, `lex.50.50.enru.s2t.bin`,
  `vocab.enru.spm`), plus further language-pair models downloaded on demand
  from Firefox Remote Settings.
- Source: <https://github.com/mozilla/firefox-translations-models>. Copyright
  Mozilla Foundation and contributors.
- Licensed under the **Mozilla Public License 2.0** (MPL-2.0),
  <https://www.mozilla.org/MPL/2.0/>. Full text:
  `ThirdParty/MPL-2.0.txt`. The model files are unmodified; their source is
  available from the link above.

## Transitive AndroidX and utility libraries

- `androidx.media3:*` 1.7.1 and its `androidx.*` runtime dependencies
  (annotation, collection, core, lifecycle, etc.), **Guava**
  (`com.google.guava:guava`), and other Apache-2.0 transitives pulled in by
  Media3 / SMBJ are distributed under the **Apache License, Version 2.0**
  (`ThirdParty/Apache-2.0.txt`). Their copyright notices are retained in the
  packaged metadata.
