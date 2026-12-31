# Security policy

## Supported versions

Security fixes are provided for the latest pre-release or stable build published on the [Releases](https://github.com/DarikEcle/kuru-player/releases) page. Older builds and modified APKs are not supported.

## Reporting a vulnerability

Please report security issues **privately** — do not open a public issue, discussion or pull request with exploit details.

1. Open the repository's **Security** tab and click **Report a vulnerability** (GitHub Private Vulnerability Reporting):
   <https://github.com/DarikEcle/kuru-player/security/advisories/new>
2. Describe the issue: affected Kürü version (About → version), headset, steps to reproduce, impact, and any proof-of-concept or log excerpt.
3. Remove personal data, local file paths, credentials and media you do not have the right to share from logs and screenshots.

If private reporting is unavailable, open a minimal public issue asking for a private contact channel without disclosing the vulnerability details.

## Scope

In scope:

- Kürü's own code and the shipped APK (`com.kuruplayer.player`), including the local network / streaming stack (SMB, NFS, SFTP/SSH, WebDAV, UPnP/DLNA, media servers, URL streams), the encrypted vault and the update check.

Out of scope:

- Vulnerabilities in third-party components (Media3 / ExoPlayer, FFmpeg, SMBJ, JSch, CyberLink UPnP, Vosk, TinyASR, Mozilla translation models, Meta XR SDK, Unity): please report them upstream as well; Kürü will update the bundled component when a fix is available.
- Issues that require a modified APK, a rooted headset or physical access to an unlocked device.
- Configuration or missing security headers on third-party servers you connect to.

## What to expect

This is a volunteer open-source beta project. Reports are reviewed on a best-effort basis; no fixed response or fix deadline is guaranteed. Please allow reasonable time to investigate and release a fix before public disclosure.

## Safe testing

Test only on your own device and media. Do not access other people's servers or data, and do not run denial-of-service or destructive tests.
