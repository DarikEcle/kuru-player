# Kürü

**Reproductor multimedia VR de código abierto para Quest 3 / 3S.**

[English](README.md) · [Русский](README.ru.md) · [日本語](README.ja.md) · [Français](README.fr.md) · [Italiano](README.it.md) · [Português](README.pt.md)

**Kürü** es un reproductor multimedia VR independiente para Quest 3 / 3S. Reproduce vídeo normal, 180° y 360°, convierte películas 2D en 3D estereoscópico en tiempo real en el visor y añade audio espacial, iluminación ambiental y un gestor de archivos integrado para almacenamiento local, recursos de red y servidores multimedia. Requiere ARM64 y Android 12 o superior.

Sin anuncios, cuentas ni telemetría. Kürü es de código abierto bajo **GPL-3.0**. Descarga el APK más reciente en [Releases](https://github.com/DarikEcle/kuru-player/releases).

**Beta.** El proyecto está listo, pero algunas funciones aún necesitan pruebas adicionales, por lo que Kürü se encuentra actualmente en fase **beta**. Si encuentras errores o tienes propuestas para mejorar el reproductor, deja tus comentarios en [Issues](https://github.com/DarikEcle/kuru-player/issues).

## Características

- **Vídeo VR y 3D** — 180°/360° SBS/OU nativo, MV-HEVC, HEVC con capa alfa, H.264 MVC (3D Blu-ray ISO/SSIF/MKV), SBS/OU plano; decodificación por hardware con alternativas por software (AV1/dav1d, VC-1).
- **2D→3D en tiempo real** — profundidad en el dispositivo con ZipDepth (modos Neural, Motion, Hybrid y el modo experimental Neural NPU con respaldo en GPU), recorte por profundidad, ajuste de IPD y altura de ojos, pantalla curva, suavizado de bordes, recorte automático y compensación de movimiento.
- **Audio** — decodificación AC-3, E-AC-3, TrueHD y DTS, sonido espacial según la imagen, ecualizador, reverberación, limitador y pistas ambisónicas.
- **Visualizador de música** — ocho escenas procedurales infinitas (incluida Sound Wave) en forma de cuadrado, círculo o esfera de 180°, con brillo por bombo y contraste inverso.
- **Subtítulos** — integrados y externos SRT/VTT/ASS/SSA, PGS/VobSub, subtítulos automáticos en el dispositivo, subtítulos en directo y traducción sin conexión.
- **Fuentes y gestor de archivos** — almacenamiento local y USB, SMB 2/3, NFS, SFTP/SSH con consola SSH integrada y botones personalizados para controlar dispositivos (por ejemplo, encender, apagar o reiniciar un equipo), WebDAV, navegador y receptor UPnP/DLNA, servidores multimedia y URL directas; copiar, mover, renombrar, eliminar, miniaturas y paginación.
- **Extras** — caja fuerte cifrada, visor/editor de texto, teclado en pantalla con entrada de voz, passthrough ambiental.

## Compilar desde el código fuente

El proyecto de Unity está en [`app/`](app). Se compila con Unity 6000.6.6f1 (Android, ARM64, IL2CPP, URP) y OpenXR; el punto de entrada por lotes es `KuruPlayer.EditorTools.BuildApk.Build`. Los componentes nativos están en `app/native` y `tools/`, y los complementos Java en `app/Assets/Plugins/Android/`. Las notas de compilación y el inventario de dependencias de terceros están en [`docs/`](docs); los pasos de compilación, en [`BUILDING.md`](BUILDING.md).

## Licencia y avisos

Kürü se distribuye bajo la **GNU GPL v3.0** — consulta [`LICENSE`](LICENSE). El APK incluye componentes GPL-3.0 (decodificador FFmpeg de Jellyfin Media3, NextLib media3ext, compilación FFmpeg HEVC y TinyASR), por lo que la aplicación distribuida es una obra combinada bajo GPL-3.0. Los avisos de derechos de autor, los textos de las licencias y los enlaces al código fuente están en [`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md).

Quest, Unity, Android, Dolby, DTS, Blu-ray Disc, DLNA, Plex, Jellyfin, Emby y otros nombres son marcas de sus respectivos propietarios. Kürü no está afiliado ni respaldado por ninguno de ellos. Las tecnologías de códecs de vídeo y audio pueden estar cubiertas por patentes. La licencia GPL-3.0 otorga el derecho a usar, estudiar, modificar y redistribuir el código de Kürü, pero no concede derechos de patente sobre esas tecnologías ni sustituye el asesoramiento legal.
