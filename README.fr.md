# Kürü

**Lecteur multimédia VR open source pour Quest 3 / 3S.**

[English](README.md) · [Русский](README.ru.md) · [日本語](README.ja.md) · [Español](README.es.md) · [Italiano](README.it.md) · [Português](README.pt.md)

**Kürü** est un lecteur multimédia VR autonome pour Quest 3 / 3S. Il lit les vidéos 2D, 180° et 360°, convertit les films 2D en 3D stéréoscopique en temps réel dans le casque et ajoute un son spatial, un éclairage d'ambiance et un gestionnaire de fichiers intégré pour le stockage local, les partages réseau et les serveurs multimédias. Nécessite ARM64 et Android 12 ou version ultérieure.

Sans publicité, sans compte, sans télémétrie. Kürü est open source sous **GPL-3.0**. Téléchargez le dernier APK dans [Releases](https://github.com/DarikEcle/kuru-player/releases).

**Bêta.** Le projet est prêt, mais certaines fonctions nécessitent encore des tests supplémentaires : Kürü est donc actuellement en **bêta**. Si vous rencontrez des bugs ou avez des idées d'amélioration du lecteur, laissez vos remarques dans [Issues](https://github.com/DarikEcle/kuru-player/issues).

## Fonctionnalités

- **Vidéo VR et 3D** — 180°/360° SBS/OU natif, MV-HEVC, HEVC avec couche alpha, H.264 MVC (3D Blu-ray ISO/SSIF/MKV), SBS/OU plat ; décodage matériel avec solutions logicielles de secours (AV1/dav1d, VC-1).
- **2D→3D en temps réel** — profondeur calculée sur l'appareil avec ZipDepth (modes Neural, Motion, Hybrid et le mode expérimental Neural NPU avec repli sur GPU), découpe par profondeur, réglage IPD et hauteur des yeux, écran incurvé, adoucissement des bords, recadrage automatique et compensation de mouvement.
- **Audio** — décodage AC-3, E-AC-3, TrueHD et DTS, son spatial aligné sur l'image, égaliseur, réverbération, limiteur et pistes ambisoniques.
- **Visualiseur musical** — huit scènes procédurales infinies (dont Sound Wave) en carré, cercle ou sphère 180°, avec luminosité pilotée par le kick et contraste inversé.
- **Sous-titres** — intégrés et externes SRT/VTT/ASS/SSA, PGS/VobSub, sous-titres automatiques sur l'appareil, sous-titres en direct et traduction hors ligne.
- **Sources et gestionnaire de fichiers** — stockage local et USB, SMB 2/3, NFS, SFTP/SSH avec console SSH intégrée et boutons personnalisés pour piloter vos appareils (par exemple allumer, éteindre ou redémarrer un ordinateur), WebDAV, navigateur et récepteur UPnP/DLNA, serveurs multimédias et URL directes ; copier, déplacer, renommer, supprimer, miniatures et pagination.
- **Extras** — coffre chiffré, visionneuse/éditeur de texte, clavier à l'écran avec saisie vocale, passthrough d'ambiance.

## Compilation depuis les sources

Le projet Unity se trouve dans [`app/`](app). Il se compile avec Unity 6000.6.6f1 (Android, ARM64, IL2CPP, URP) et OpenXR ; le point d'entrée en lot est `KuruPlayer.EditorTools.BuildApk.Build`. Les composants natifs sont dans `app/native` et `tools/`, les plugins Java dans `app/Assets/Plugins/Android/`. Les notes de compilation et l'inventaire des dépendances tierces sont dans [`docs/`](docs) ; les étapes de compilation sont dans [`BUILDING.md`](BUILDING.md).

## Licence et mentions

Kürü est distribué sous **GNU GPL v3.0** — voir [`LICENSE`](LICENSE). L'APK embarque des composants GPL-3.0 (décodeur FFmpeg de Jellyfin Media3, NextLib media3ext, compilation FFmpeg HEVC et TinyASR) ; l'application distribuée est donc une œuvre combinée sous GPL-3.0. Les mentions de droits d'auteur, les textes des licences et les liens vers les sources figurent dans [`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md).

Quest, Unity, Android, Dolby, DTS, Blu-ray Disc, DLNA, Plex, Jellyfin, Emby et les autres noms cités sont des marques de leurs propriétaires respectifs. Kürü n'est affilié à aucun d'entre eux et n'est pas approuvé par eux. Les technologies de codecs vidéo et audio peuvent être couvertes par des brevets. La licence GPL-3.0 donne le droit d'utiliser, d'étudier, de modifier et de redistribuer le code de Kürü, mais ne confère aucun droit de brevet sur ces technologies et ne remplace pas un conseil juridique.
