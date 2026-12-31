# Building Kürü from source

## Requirements

- Windows (the project is developed and built on Windows).
- **Unity 6000.6.6f1** with Android Build Support (Android SDK & NDK Tools, OpenJDK). The exact Unity version matters — the project was built with it.
- Unity packages listed in `app/Packages/manifest.json` (URP, Sentis, OpenXR, Meta XR SDK, TextMeshPro, …); Unity resolves them on first open.
- `adb` (Android platform-tools) only for installing the APK on a headset.

## Project layout

- `app/` — Unity project (`Assets/`, `ProjectSettings/`, `Packages/`).
- `app/Assets/KuruPlayer/Scripts/` — C# game/UI code (entry point `PlayerBootstrap.cs`).
- `app/Assets/Plugins/Android/` — Java plugins, Gradle template (`mainTemplate.gradle`), manifest, prebuilt jars and native libraries.
- `app/Assets/KuruPlayer/Resources/Shaders/` — URP/visualizer shaders.
- `app/native/` — C++ sources for native bridges (`ambient_hevc.cpp`, `ambient_mvc.cpp`, `ambient_oes.cpp`, `tinyasr_jni.cpp`).
- `third_party/altc264/` — vendored Rust source for the H.264 MVC decoder.
- `tools/` — helper scripts, including native build scripts (`build_native_hevc.py`, `build_native_mvc.py`, `build_altc264.py`, `build_tinyasr.py`).
- `docs/` — notices and development notes; `docs/licenses/` — full licence texts.
- `LICENSE`, `THIRD_PARTY_NOTICES.md` — project licence (GPL-3.0) and third-party notices.

## Build APK

### From the Unity editor

1. Open `app/` in Unity 6000.6.6f1.
2. **File → Build Settings → Android → Switch Platform** if needed.
3. **Build**, or use **KuruPlayer → Build APK** (internal menu name).
4. The APK is written to `app/Builds/Kuru-v<version>.apk` (for example
   `app/Builds/Kuru-v0.1.0-beta.1.apk`).

### Batch mode (command line)

```powershell
$unity = 'C:\Program Files\Unity\Hub\Editor\6000.6.6f1\Editor\Unity.exe'
$proj  = (Resolve-Path .\app).Path
$log   = (Join-Path (Get-Location) 'build.log')
Start-Process $unity -Wait -NoNewWindow -ArgumentList @(
  '-batchmode','-quit','-projectPath',$proj,
  '-executeMethod','KuruPlayer.EditorTools.BuildApk.Build',
  '-logFile',$log
)
```

A full IL2CPP build takes roughly 10–25 minutes. Success is reported in the log as
`[KuruPlayer] Build Succeeded` and `Build Finished, Result: Success`.

### Build configuration

- Target: Android, ARM64 (`arm64-v8a`), IL2CPP, min SDK 32, target SDK 36.
- Application id: `com.kuruplayer.player` (Unity `applicationIdentifier`); display name: `Kürü`, company `DarikEcle` in `ProjectSettings.asset`.
- Public versioning: `bundleVersion` is the release tag (`0.1.0-beta.1` for the first public release), `AndroidBundleVersionCode` starts at `1` and must be increased for every release (never decrease it).
- Gradle dependencies: `app/Assets/Plugins/Android/mainTemplate.gradle`.
- Machine-specific Unity settings (SDK/NDK paths, signing) are not committed; configure them in Unity Preferences / Build Settings.

## Native components and third-party sources

Prebuilt native libraries live in `app/Assets/Plugins/Android/arm64-v8a/`. Their
upstream versions, commits and licences are listed in
[`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md). If you modify or replace a
bundled component, update `THIRD_PARTY_NOTICES.md`, the texts in
`app/Assets/StreamingAssets/ThirdParty/` and the in-app About → Licences pages.

## Signing release APKs

Unity signs local builds with the machine's debug key. Official releases are
re-signed after the build with a private release keystore that is kept outside
the repository and is never committed. Back up the keystore and its passwords:
losing them prevents future APKs from updating installed copies.

```powershell
$env:KURU_KEYSTORE = 'D:\keys\kuru-release.keystore'
$env:KURU_KEYSTORE_PASS = '...'
$env:KURU_KEY_PASS = '...'   # optional, defaults to the keystore password
$env:KURU_KEY_ALIAS = 'kuru' # optional
powershell -ExecutionPolicy Bypass -File tools\sign_release.ps1 `
  -Apk app\Builds\Kuru-v0.1.0-beta.1.apk
apksigner verify --print-certs app\Builds\Kuru-v0.1.0-beta.1.apk
```

`sign_release.ps1` needs `apksigner` from the Android SDK build-tools in
`PATH` (or in the `APKSIGNER` environment variable). It replaces the debug
signature with the release key (APK Signature Scheme v2/v3) and verifies the
result. Never distribute a debug-signed APK, and never commit the keystore or
its passwords.

## Before releasing

- Set `bundleVersion` in `app/ProjectSettings/ProjectSettings.asset` to the
  release version (`0.1.0-beta.2`, …) and increase `AndroidBundleVersionCode`.
- Re-sign the APK with the release keystore (see above) and publish its
  SHA-256 checksum next to the APK.
- Update `BuildTag` in `app/Assets/KuruPlayer/Scripts/AppUI.cs` to the same
  public version (`v0.1.0-beta.1`, …); it is shown in About.
- Because the APK bundles GPL-3.0 components, publish the corresponding source
  and ship `LICENSE` and `THIRD_PARTY_NOTICES.md` with every release.
- Verify the APK on a headset; do not assume a successful compile means the
  feature works on device.
