# Kürü

**Open-source VR media player for Meta Quest.**

[Русский](README.ru.md) · [日本語](README.ja.md) · [Español](README.es.md) · [Français](README.fr.md) · [Italiano](README.it.md) · [Português](README.pt.md)

Kürü is a standalone VR media player for Meta Quest. It plays flat, 180° and 360° video, converts ordinary 2D films to stereoscopic 3D in real time on the headset, and adds spatial audio, ambient lighting and a built-in file manager for local storage, LAN shares and media servers. Runs on Meta Quest 3 / 3S (ARM64, Android 12+).

No ads, no accounts, no telemetry. Kürü is open source under **GPL-3.0**. Download the latest APK from [Releases](../../releases).

**Beta.** The project is ready, but some features still need additional testing, so Kürü is currently in **beta**. If you encounter bugs or have ideas for improving the player, please leave your feedback in [Issues](../../issues).

## Screenshots

<p align="center">
  <img src="docs/screenshots/player-ui-visualizer.jpg" alt="Kürü player UI with ambient music visualizer" width="100%">
</p>
<p align="center">
  <img src="docs/screenshots/voice-text-editor.jpg" alt="Text editor with on-screen keyboard and voice input" width="49%">
  <img src="docs/screenshots/filters-visuals-directory.jpg" alt="Visuals, Filters and Directory panels" width="49%">
</p>
<p align="center">
  <img src="docs/screenshots/render-scale-subtitles-translation.jpg" alt="Render scale, tracks, auto-subtitles and offline translation" width="49%">
  <img src="docs/screenshots/ssh-sftp-mods-2d3d.jpg" alt="SSH/SFTP, mods and real-time 2D→3D tweaks" width="49%">
</p>

## Features

- **VR and 3D video** — native 180°/360° SBS/OU, MV-HEVC and HEVC alpha-layer video, H.264 MVC (3D Blu-ray ISO/SSIF/MKV), flat SBS/OU; hardware decoding with software fallbacks (AV1/dav1d, VC-1).
- **Real-time 2D→3D** — on-device depth with the ZipDepth model (Neural, Motion, Hybrid and the experimental Neural NPU mode with GPU fallback), depth cut-out, eye-height and IPD adjustment, curved screen, edge fade, auto-crop and motion handling.
- **Audio** — AC-3, E-AC-3, TrueHD and DTS decoding, spatial "sound from the picture" positioning, EQ, reverb, limiter and ambisonic tracks.
- **Music visualizer** — eight endless procedural scenes (including Sound Wave) with square, circle or 180° sphere shapes, with kick-driven brightness and inverse contrast.
- **Subtitles** — embedded and sidecar SRT/VTT/ASS/SSA, PGS/VobSub, on-device auto-subtitles, live captions and offline translation.
- **Sources and file manager** — local storage and USB, SMB 2/3, NFS, SFTP/SSH with a built-in SSH console and custom device-control buttons (for example, to turn a device on or off, reboot or lock it), WebDAV, UPnP/DLNA browser and renderer, media servers, direct URLs; copy, move, rename, delete, thumbnails and paging.
- **Extras** — encrypted vault, text viewer/editor, on-screen keyboard with voice input, ambient passthrough, 7 UI languages (English, Русский, 日本語, Español, Français, Italiano, Português).

## Build from source

The Unity project is in [`app/`](app). It is built with Unity 6000.6.6f1 (Android, ARM64, IL2CPP, URP) and OpenXR; the batch entry point is `KuruPlayer.EditorTools.BuildApk.Build`. Native components live in `app/native` and `tools/`, Java plugins in `app/Assets/Plugins/Android/`. Build notes and the third-party dependency inventory are in [`docs/`](docs); build steps are in [`BUILDING.md`](BUILDING.md).

## Licence and notices

Kürü is distributed under the **GNU General Public License v3.0** — see [`LICENSE`](LICENSE). The APK bundles GPL-3.0 components (Jellyfin Media3 FFmpeg decoder, NextLib media3ext, an FFmpeg HEVC build and TinyASR), so the distributed application is a combined work under GPL-3.0. Copyright notices, licence texts and source links are listed in [`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md).

Meta Quest, Unity, Android, Dolby, DTS, Blu-ray Disc, DLNA, Plex, Jellyfin, Emby and other names are trademarks of their respective owners. Kürü is not affiliated with or endorsed by any of them. Video and audio codecs may be covered by patents. The GPL-3.0 licence gives you the right to use, study, modify and redistribute the Kürü code, but it grants no patent rights to those codec technologies and is not a substitute for legal advice.
