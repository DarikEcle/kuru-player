# Kürü

**Lettore multimediale VR open source per Quest 3 / 3S.**

[English](README.md) · [Русский](README.ru.md) · [日本語](README.ja.md) · [Español](README.es.md) · [Français](README.fr.md) · [Português](README.pt.md)

**Kürü** è un lettore multimediale VR autonomo per Quest 3 / 3S. Riproduce video 2D, 180° e 360°, converte i film 2D in 3D stereoscopico in tempo reale nel visore e aggiunge audio spaziale, illuminazione ambientale e un file manager integrato per archiviazione locale, condivisioni di rete e server multimediali. Richiede ARM64 e Android 12 o successivo.

Nessuna pubblicità, nessun account, nessuna telemetria. Kürü è open source con licenza **GPL-3.0**. Scarica l'APK più recente da [Releases](https://github.com/DarikEcle/kuru-player/releases).

**Beta.** Il progetto è pronto, ma alcune funzioni richiedono ancora test aggiuntivi, quindi al momento Kürü è in versione **beta**. Se riscontri bug o hai proposte per migliorare il lettore, lascia il tuo feedback in [Issues](https://github.com/DarikEcle/kuru-player/issues).

## Funzionalità

- **Video VR e 3D** — 180°/360° SBS/OU nativo, MV-HEVC, HEVC con livello alfa, H.264 MVC (3D Blu-ray ISO/SSIF/MKV), SBS/OU piatto; decodifica hardware con alternative software (AV1/dav1d, VC-1).
- **2D→3D in tempo reale** — profondità calcolata sul dispositivo con ZipDepth (modalità Neural, Motion, Hybrid e la modalità sperimentale Neural NPU con fallback su GPU), ritaglio per profondità, regolazione di IPD e altezza occhi, schermo curvo, sfumatura dei bordi, ritaglio automatico e compensazione del movimento.
- **Audio** — decodifica AC-3, E-AC-3, TrueHD e DTS, audio spaziale allineato all'immagine, equalizzatore, riverbero, limitatore e tracce ambisoniche.
- **Visualizzatore musicale** — otto scene procedurali infinite (tra cui Sound Wave) in forma di quadrato, cerchio o sfera 180°, con luminosità dal kick e contrasto inverso.
- **Sottotitoli** — integrati ed esterni SRT/VTT/ASS/SSA, PGS/VobSub, sottotitoli automatici sul dispositivo, sottotitoli in tempo reale e traduzione offline.
- **Sorgenti e file manager** — archiviazione locale e USB, SMB 2/3, NFS, SFTP/SSH con console SSH integrata e pulsanti personalizzati per controllare i dispositivi (ad esempio accendere, spegnere o riavviare un dispositivo), WebDAV, browser e renderer UPnP/DLNA, server multimediali e URL diretti; copia, sposta, rinomina, elimina, miniature e paginazione.
- **Extra** — cassaforte cifrata, visualizzatore/editor di testo, tastiera su schermo con input vocale, passthrough ambientale.

## Compilazione dai sorgenti

Il progetto Unity si trova in [`app/`](app). Si compila con Unity 6000.6.6f1 (Android, ARM64, IL2CPP, URP) e OpenXR; il punto di ingresso batch è `KuruPlayer.EditorTools.BuildApk.Build`. I componenti nativi sono in `app/native` e `tools/`, i plugin Java in `app/Assets/Plugins/Android/`. Le note di compilazione e l'elenco delle dipendenze di terze parti sono in [`docs/`](docs); i passaggi di compilazione in [`BUILDING.md`](BUILDING.md).

## Licenza e avvisi

Kürü è distribuito con **GNU GPL v3.0** — vedi [`LICENSE`](LICENSE). L'APK include componenti GPL-3.0 (decoder FFmpeg di Jellyfin Media3, NextLib media3ext, build FFmpeg HEVC e TinyASR), quindi l'applicazione distribuita è un'opera combinata sotto GPL-3.0. Avvisi di copyright, testi delle licenze e link ai sorgenti sono in [`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md).

Quest, Unity, Android, Dolby, DTS, Blu-ray Disc, DLNA, Plex, Jellyfin, Emby e gli altri nomi citati sono marchi dei rispettivi proprietari. Kürü non è affiliato né approvato da nessuno di essi. Le tecnologie dei codec video e audio possono essere coperte da brevetti. La licenza GPL-3.0 concede il diritto di usare, studiare, modificare e ridistribuire il codice di Kürü, ma non attribuisce diritti di brevetto su tali tecnologie e non sostituisce una consulenza legale.
