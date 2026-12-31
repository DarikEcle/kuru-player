# Kürü

**Player de mídia VR de código aberto para Quest 3 / 3S.**

[English](README.md) · [Русский](README.ru.md) · [日本語](README.ja.md) · [Español](README.es.md) · [Français](README.fr.md) · [Italiano](README.it.md)

**Kürü** é um player de mídia VR independente para Quest 3 / 3S. Reproduz vídeos comuns, 180° e 360°, converte filmes 2D em 3D estereoscópico em tempo real no headset e adiciona áudio espacial, iluminação ambiente e um gerenciador de arquivos integrado para armazenamento local, compartilhamentos de rede e servidores de mídia. Requer ARM64 e Android 12 ou superior.

Sem anúncios, contas ou telemetria. Kürü é de código aberto sob **GPL-3.0**. Baixe o APK mais recente em [Releases](https://github.com/DarikEcle/kuru-player/releases).

**Beta.** O projeto está pronto, mas alguns recursos ainda precisam de testes adicionais, por isso Kürü está atualmente em **beta**. Se você encontrar bugs ou tiver sugestões para melhorar o player, deixe seu feedback em [Issues](https://github.com/DarikEcle/kuru-player/issues).

## Recursos

- **Vídeo VR e 3D** — 180°/360° SBS/OU nativo, MV-HEVC, HEVC com camada alfa, H.264 MVC (3D Blu-ray ISO/SSIF/MKV), SBS/OU plano; decodificação por hardware com alternativas em software (AV1/dav1d, VC-1).
- **2D→3D em tempo real** — profundidade calculada no dispositivo com ZipDepth (modos Neural, Motion, Hybrid e o modo experimental Neural NPU com fallback para GPU), recorte por profundidade, ajuste de IPD e altura dos olhos, tela curva, suavização de bordas, corte automático e compensação de movimento.
- **Áudio** — decodificação AC-3, E-AC-3, TrueHD e DTS, áudio espacial alinhado à imagem, equalizador, reverb, limitador e faixas ambisônicas.
- **Visualizador de música** — oito cenas procedurais infinitas (incluindo Sound Wave) em formato de quadrado, círculo ou esfera 180°, com brilho pelo bumbo e contraste inverso.
- **Legendas** — embutidas e externas SRT/VTT/ASS/SSA, PGS/VobSub, legendas automáticas no dispositivo, legendas ao vivo e tradução offline.
- **Fontes e gerenciador de arquivos** — armazenamento local e USB, SMB 2/3, NFS, SFTP/SSH com console SSH integrado e botões personalizados para controlar dispositivos (por exemplo, ligar, desligar ou reiniciar um aparelho), WebDAV, navegador e renderizador UPnP/DLNA, servidores de mídia e URLs diretas; copiar, mover, renomear, excluir, miniaturas e paginação.
- **Extras** — cofre criptografado, visualizador/editor de texto, teclado na tela com entrada de voz, passthrough ambiente.

## Compilar a partir do código-fonte

O projeto Unity está em [`app/`](app). É compilado com Unity 6000.6.6f1 (Android, ARM64, IL2CPP, URP) e OpenXR; o ponto de entrada em lote é `KuruPlayer.EditorTools.BuildApk.Build`. Componentes nativos ficam em `app/native` e `tools/`, plugins Java em `app/Assets/Plugins/Android/`. Notas de compilação e o inventário de dependências de terceiros estão em [`docs/`](docs); as etapas de compilação, em [`BUILDING.md`](BUILDING.md).

## Licença e avisos

Kürü é distribuído sob a **GNU GPL v3.0** — veja [`LICENSE`](LICENSE). O APK inclui componentes GPL-3.0 (decodificador FFmpeg do Jellyfin Media3, NextLib media3ext, build FFmpeg HEVC e TinyASR), portanto o aplicativo distribuído é uma obra combinada sob GPL-3.0. Avisos de direitos autorais, textos das licenças e links para o código-fonte estão em [`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md).

Quest, Unity, Android, Dolby, DTS, Blu-ray Disc, DLNA, Plex, Jellyfin, Emby e outros nomes são marcas registradas de seus respectivos proprietários. Kürü não é afiliado nem endossado por nenhum deles. Tecnologias de codecs de vídeo e áudio podem estar protegidas por patentes. A licença GPL-3.0 concede o direito de usar, estudar, modificar e redistribuir o código do Kürü, mas não concede direitos de patente sobre essas tecnologias nem substitui aconselhamento jurídico.
