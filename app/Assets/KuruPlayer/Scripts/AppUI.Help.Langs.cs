using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace KuruPlayer
{
    // Additional Help window languages. The Russian and English sources stay
    // in AppUI.Help.cs; the tab order is defined there by HelpSources.
    public sealed partial class AppUI
    {
        private const string HelpFooterJapanese =
            "右スティック 上下 — スクロール   ·   グリップ + 移動 — パネル・ウィンドウ・キーボードをドラッグ";
        private const string HelpFooterSpanish =
            "Stick derecho arriba/abajo — desplazar   ·   Grip + mover — arrastrar panel, ventana o teclado";
        private const string HelpFooterFrench =
            "Stick droit haut/bas — faire défiler   ·   Grip + déplacer — déplacer panneau, fenêtre ou clavier";
        private const string HelpFooterItalian =
            "Stick destro su/giù — scorrere   ·   Grip + muovi — trascina pannello, finestra o tastiera";
        private const string HelpFooterPortugueseBr =
            "Analógico direito cima/baixo — rolar   ·   Grip + mover — arrastar painel, janela ou teclado";

        private const string HelpJapanese = @"# クイックガイド

* インターフェースはリソースを消費します。動画視聴中はインターフェースを非表示にしてください。

## コントローラー操作

* [トリガー]: ファイルの選択、ボタンの押下、スライダーのドラッグ、シーク。
* [Grip (グリップ)] **+ 手の移動:**
  * メニューに向ける — **UIパネルを空間内で移動**します。
  * 開いているウィンドウ（Help、テキストビューアー、画面キーボード）に向ける — **そのウィンドウを移動**します。
  * 動画に向ける — **画面の回転**、またはVR球体のオービット（180°/360°動画用）。
* [右スティック]:
  * *上下:* 音量調整（リスト上にない場合）、またはフォルダのページ送り。
  * *左右:* 動画のシーク（またはVR球体の30°快適回転）。
* [Aボタン]: 再生 / 一時停止。
* [Bボタン]:
  * *短押し:* インターフェースの表示 / 非表示。
  * *長押し (3秒):* アプリ終了メニューを表示。
* [スティック押し込み (Axis Click)]: VR視点の中央合わせ、または画面位置のリセット。

## ファイルマネージャー

* **ナビゲーション:** 左にフォルダ、右に動画と画像が表示されます。下部の矢印またはスティックでページを切り替えます。
* **コンテキストメニュー:** ファイルまたはリストの空きスペースを**長押し**するとメニューが開きます: [Copy]（コピー）、[Cut]（切り取り）、[Paste]（貼り付け）、[Rename]（名前変更）、[Delete]（削除）。
* **仮想キーボード:** テキスト入力が必要なとき（SMB/NFS/メディアサーバー接続や名前変更など）に表示されます。入力欄を隠す場合は **Grip でつかんでドラッグ**できます。位置はアプリ終了まで保持されます。
* **ソース:** ローカルストレージ、**USBドライブ**、**SMB**（Windowsのネットワーク共有。[Discover] — 検索、[Connect] — 接続）、**NFS**（Linux/NASのNFSv3エクスポート）、**UPnP**（ホームメディアサーバー）、**WebDAV**、直接の**URL動画**（http/https）、**メディアサーバー Plex / Jellyfin / Emby** に対応しています。
* **長い読み込み:** フォルダを開く、ストリームを準備する、MVC/ISOを検査する、最初のフレームを準備する間は **[Processing...]** ウィンドウが表示され、再生準備完了またはエラーで閉じます。

## WebDAV

* 接続: [Directory] → [WebDAV]。アドレス: [webdav://host/path] または [webdavs://host/path]（HTTPS）。Yandex Diskの例: [webdav://webdav.yandex.ru]。アドレスがファイルを指す場合（[webdav://host/path/movie.mp4]）は、フォルダではなくそのファイルを直接開きます。
* [User]/[Password]: ログインとパスワード（Basic認証）。Yandex DiskやNextcloudでは [Bearer token] を有効にしてOAuthトークンまたはアプリパスワードを入力できます。
* [Trust self-signed HTTPS]: この接続で未検証の証明書を許可します。自己署名またはローカル証明書の HTTPS でのみ必要で、通常の http:// ではオフのままにしてください。
* [Connect]: サーバーのフォルダを開きます。以降の操作は通常のファイルマネージャーと同じです。サーバー直下で [Up] を押すとローカルストレージに戻ります。
* 動画と音声は直接ストリーミング（シーク対応）。画像はプログレスバー付きで一時フォルダにバッファされます。
* 直近4台のサーバーが [Recent] リストに保存されます。[X] でエントリを削除、[Clear] で入力欄を消去します（[Recent] リストはそのままです）。パスワードはアプリの非公開ストレージにのみ保存され、表示やログに出力されることはありません。
* ファイル操作（[Copy]、[Cut]、[Paste]、[Rename]、[Delete]）はWebDAV上、およびWebDAVとローカルストレージ間で動作します。
* WebDAV上のテキストファイル（.txt、.md）はテキストエディターで開けます。アプリの専用一時フォルダーへダウンロードされ（上限1MB）、編集後に [Save] でサーバーへ保存し直せます。

## SSH / SFTP

* 接続: [Directory] → [SSH / SFTP]。プロファイルには名前、ホスト、ポート、ユーザー、OS（Windows 10/11 または Linux）、認証（パスワードまたは秘密鍵）、コマンドボタンを保存します。
* パスワード、秘密鍵、パスフレーズ、コマンド履歴は Android Keystore の鍵（AES-256-GCM）で暗号化され、PlayerPrefs やプロファイル JSON、ログには残りません。Keystore の鍵を失うと復元できないので再入力してください。
* 秘密鍵は [Private key] からファイルを選択して取り込みます（OpenSSH/PEM、256KB まで）。パスフレーズも Keystore に保存されます。
* 初回接続ではサーバー鍵の SHA-256 フィンガープリントを表示し、[Trust & connect] で信頼します。変更時は [Replace key & connect] を明示的に押すまで接続をブロックします。
* [Files] はホームフォルダーを通常のブラウザーで開きます（sftp://プロファイル/パス）。動画・音声はシーク付きでストリーミング、画像とテキストは一時フォルダーへダウンロード。コピー・切り取り・貼り付け・名前の変更・削除、スクリーンショット保存にも対応します。
* [Console] は SSH コンソールです（PTY、行単位の出力、^C/Tab/Esc 対応、全画面アプリは非対応）。[Command...] で 1 行送信、[History] は直近 50 コマンド（暗号化保存）、[Reconnect] で再接続、[Files] でブラウザーへ。
* [Buttons] はプロファイルごとのコマンドボタン（ラベル、コマンド、実行前確認）。Windows の新規プロファイルには [Shutdown PC]（shutdown /s /t 0）が既定で入ります。コンソールでは同じ SSH セッションの exec で実行し、シャットダウン系は送信後の切断を成功とみなします。Linux の電源オフには sudo 権限が必要です。
* 接続タイムアウトは 4 秒なので、PC の電源が切れていても UI は固まりません。Windows のコマンドは cmd または powershell で実行します（プロファイルで切替）。

## NFS

* 接続: [Directory] → [NFS network]。アドレス: [nfs://host/export/path] または [host:/export/path]（例: [nfs://192.168.1.10/mnt/media]）。
* パスなしの [nfs://host] で [Connect] を押すと、サーバーのエクスポート一覧（MOUNT v3）が表示されます。一覧からフォルダを選択してください。[Up] でフォルダを上がるとエクスポート一覧、さらにローカルストレージへ戻ります。
* [Discover] はサーバーがサービスを告知していれば mDNS（_nfs._tcp）でローカルネットワークのNFSサーバーを探します。
* [UID] と [GID] は AUTH_SYS のIDで、既定は 0（root/anonymous）です。root_squash やアクセス制限がある場合はサーバーユーザーの uid/gid を入力してください。NFSv3 ではログインやパスワードは使いません。
* 動画と音声はループバックプロキシ経由でシーク付きストリーミング、画像とテキストはキャッシュへダウンロードされます。
* [Copy]、[Cut]、[Paste]、[Rename]、[Delete] は NFS 上および NFS とローカル間で動作します。直近4件のアドレスは [Recent] に保存され、[Clear] で UID/GID をリセットします。
* サーバー側で NFSv3（TCP）、rpcbind/portmapper（111番ポート）、mountd が有効である必要があります。

## メディアサーバー（Plex / Jellyfin / Emby）

* [Directory] → [Media servers]。アドレスを入力する（Jellyfin/Emby は [http://host:8096]、Plex は [http://host:32400]）か、[Discover LAN] を押します。
* Plex: [Plex PIN] は https://plex.tv/link 用の4桁コードを表示します。Plexアカウントのログインとパスワードを入力して [Sign in] でも接続できます。二段階認証を使っている場合は Plex PIN を使用してください。
* Jellyfin: [Quick Connect] でコードを作成し、サーバーのWeb画面（Quick Connect）で承認します。または [User] + [Password] を入力して [Sign in] でログインします。
* Emby: [User] + [Password] を入力して [Sign in] でログインします。Quick Connect は Jellyfin の機能で、Emby は非対応です。
* [Trust self-signed HTTPS] は、自己署名またはローカル証明書の HTTPS アドレス（例: [https://192.168.1.10:8920] やリバースプロキシ）でのみ必要です。通常の http:// ではオフのままにしてください。
* 保存したサーバーはフォルダのように開けます。ライブラリ、Continue watching、[Search]、遅延読み込みのポスターに対応し、[X] でサーバーを削除します。
* 動画は直接再生（Direct Play、トランスコードなし）されます。外部字幕 .srt/.ass/.vtt は自動的に読み込まれます。再生位置はサーバーと同期され、ローカルではファイル名とサイズで保存されます。
* 3D Blu-ray ISO と MVC MKV は、サーバーがファイルを配信できれば再生できます（Emby、SMB、NFS、WebDAV、ローカル）。Jellyfin はライブラリに .iso を登録しません（Jellyfin の制限で、プレーヤーの制限ではありません）。

## URL動画

* [Directory] → [URL-video]: メディアファイルへの直接リンク（http:// または https://）。例: ウェブカメラ、NAS、インターネットラジオ。
* [Play]: プレーヤーがリンクを確認（HEADリクエスト）してすぐに再生を開始します。ファイルの種類は拡張子またはレスポンスのタイプから判定されます（動画・音声・画像）。
* 認証: URLに [user:pass@] を含めるか、[User]/[Password]（Basic認証）を入力します。その場合、ストリームはシーク対応のローカルプロキシ経由になります。
* [Trust self-signed HTTPS]: 未検証の証明書を許可します（自己署名証明書の HTTPS でのみ必要）。
* http:// ではフォルダを一覧できません: URLは単一ファイルです。[Up] でローカルストレージに戻ります。直近4件のリンクを記憶します。

## メイン設定（右列）

* [Ambient]: 動画の色に反応する背景照明。
* [Wrap (Projection)]: 背景照明の投影方式を選択（[Flat]、[180°]、[360°]、[Fisheye]）。
* [3D]: 通常動画向けにニューラル2D→3Dコンバーターを有効化します。[Neural] と [Motion] の2モードがあり、[Motion] は負荷が低い代わりにフレーム内に動きがある場合のみ機能します。ネイティブステレオ（ファイル名の Flat SBS/OU、MVC MKV、3D Blu-ray ISO）は自動認識され、コンバーターは不要です。MVC はソフトウェアデコードのためCPUの余裕が必要です。
* [Edge Fade / Curve]: 快適性のためのエッジのスムージングと画面の湾曲。Curve は 2D、2D→3D、Flat SBS/OU、MVC/3D Blu-ray のすべての平面画面に適用されます。球面の VR 180°/360° は湾曲しません。
* [Tracks]: 音声トラックと字幕の選択。
* [Encrypt (Vault)]: 4桁のPINコードでファイルを暗号化するウィンドウ。

## サイドパネル（ウィング）

[Preferences/VR]、[Audio]、[Visuals] を押すと詳細設定が開きます:

### Mods / Preferences（左パネル）

* [Crop]: 黒帯の自動/手動トリミング。黒帯の検出には明るいフレームが必要です（黒背景と帯が判別できないため）。必要に応じて [Crop] または [Auto re-scan] を押し直してください。自動クロップではフレームがカクつくことがあります。
* [VR Video]: VR動画の形式を選択（[180°] と [360°] 用の [Mono]/[SBS]/[OU]）。
* [Speed]: 動画の速度を0.25x〜4xに変更。
* [Refresh Rate]: ディスプレイを [100 Hz] または [120 Hz] に切り替え（対応している場合）。[120 Hz] は映像を滑らかにしますが、3D Neuralと同時に使うとマイクロスタッターやヘッドセット負荷の増加が起こることがあります。また、特に明るい部分でちらつきが生じることがあります。
* [Transparency]: 背景の透過。[Alpha-packed] はパック済み SBS フィッシュアイ用に、フレーム四隅と中央の6セグメントからマットを展開します（通常は黒背景の赤チャンネル）。色キーではなく、空いた背景を切り抜き、前景をヘッドセットのパススルー映像に合成します。[_alpha] サフィックスのファイルは自動認識されます。[Channel]（Red/Green/Blue/Luma）、[Invert matte]、[Matte level]、[Edge softness] で調整できます。[Source alpha] と色キーモードも利用可能です。
* [Passthrough]: ヘッドセットカメラの現実背景（Mixed Reality）。透過と同時に自動で有効になります。

### Audio（右パネル）

* [Spatial Audio]: 空間音声（画面に固定）。
* [EQ & Reverb]: 3バンドイコライザー、リバーブ調整、過負荷防止リミッター。
* [Master Volume]: 縦型音量スライダー。

### 2D-3D Tweaks / Depth（右パネル）

* ニューラル3Dの微調整: 深度の強さ、目の間隔（IPD）、スムージング、モーションダンピング。
* [Presets]: 設定プロファイルを最大3件保存。
* [Eye height]: 目の高さの手動キャリブレーション。
* [IPD]: 瞳孔間距離 32–80 mm（64 mm が中立）。すべてのステレオ形式に影響します: 2D→3D（視差スケール）、VR 180°/360°、Flat SBS/OU、MVC/3D Blu-ray（各目のサンプリングシフト）。

### Visuals & Filters（左右パネル）

* **基本補正:** [Sharpening]、[Saturation]、[Contrast]、[Gamma]。
* [Kaleidoscope]: 動画フレームを折りたたんで万華鏡のパターンを作ります。
* [Color]: 色分離（カラー・アイソレーション）、[Tritone]、フレームの回転/反転。
* [Hands]: コントローラーに表示する手の見た目：[Off] / [Mittens]（不透明なミトン）/ [Claws]（ハサミ状の爪）。ボタンで順に切替。ミトンはトリガーとグリップで握り込み、爪はトリガーで閉じてグリップで力を入れます。手はあらゆる動画（2D→3D、VR 180°/360°を含む）の上に描画され、パネルを隠しても表示されます。ハンドトラッキングは使いません。
* [Filters (Night)]: [Neon]、[IR]、[HDR] モード。「フラッシュライト」、ビネット、全体の色合い（[Hue]）を調整。

## 字幕

右列の [Tracks]（または [Audio] → [Tracks]）で字幕トラック、遅延・サイズ・色、外部ファイル、AUTO SUBTITLES を設定します。

* SUBTITLES の一覧で [Off] またはトラック（埋め込み、動画横の sidecar、外部/サーバー）を選択します。
* [Load external subtitle  (.srt .vtt .ass .ssa .idx)] でファイルブラウザーを開きます。.srt、.vtt、.ass、.ssa、VobSub（.idx と .sub）に対応。VobSub は PGS と同様に画像として表示されます。
* ネットワークストリーム（SMB/NFS/WebDAV/HTTP/TorrServe/メディアサーバー）では、再生を止めないため埋め込みテキスト字幕の抽出は無効です。外部 .srt または自動字幕を使用してください（MVC 3D ISO の Live PGS は動作します）。
* [Subtitle delay] の [-0.5]、[-0.1]、[+0.1]、[+0.5]、[Reset] で字幕をずらします。[Subtitle scale] はサイズ、色ボタンは文字色です。
* [Search: Auto] は字幕用の音声認識言語です。Auto（内蔵 en-ru-uk パックでは音声から言語を判定）またはインストール済み TinyASR パックの言語を切り替えます。キーボードやマイクの言語とは別に保存されます。
* [Generate subtitles] は現在の動画の音声を認識して Auto (言語) トラックを作成します。ローカルファイルとネットワークストリームの両方に対応し、処理中も字幕が順次表示されます。実行中は [Cancel generating...] になります。
* [Translate to: ...] で翻訳先を選択します（Original only、Русский、English、Español、Français、Italiano、Português、日本語）。[Translate] / [Translate active track] は自動字幕または選択中のテキスト字幕を翻訳します。元の言語は自動判定され、翻訳もストリーミングで表示されます。
* 翻訳は ru/en/es/fr/it/pt/ja のみ対応です（英語以外のペアは英語経由）。[Install translation model from device] で端末内のモデルフォルダーをインストールできます。en→ru モデルは内蔵です。他のペアは初回にインターネットからのダウンロードを確認します。
* PGS/VobSub の画像字幕は翻訳できません。歌唱や音楽は認識精度が下がるため、[Search] で言語を手動選択してください。

## Vault（暗号化）

4桁のコードで動画を暗号化できます。

* [Liveモード]: 暗号化動画を一時コピーを作らずにディスクから直接「その場で」再生します（即起動）。
* [Permanently]: ファイルを完全に復号し、オリジナルを削除します。
* 現在の動画を暗号化するには: Encryptボタンを押し、4桁のコードを入力して暗号化を押し、同じコードを再入力します（[Clear] で入力を消去）。暗号化には高速（[Fast] — ヘッダーのみ）と完全（[Full Encryption]）があります。完全暗号化には時間がかかり、「Live」復号には追加のストレージが必要です。カジュアルな覗き見からファイルを隠すだけなら [Fast] を推奨します（デフォルト）。

## 便利な機能

* [Resume]: 長い映画（10分超）を中断した場合、次回起動時に停止位置から再開できます。位置はファイル名とサイズで保存されるため、ローカル、USB、SMB、NFS、WebDAV、URL、メディアサーバーのどのソースからでも同じファイルを続きから再生できます。Plex/Jellyfin/Emby ではサーバーの位置が優先されます。
* [Auto-Play]: フォルダ内の次の動画へ自動的に切り替えます。
* [Follow Head]: インターフェースが常に視界の前に「浮いた」ままになります。
* [Eco Mode]: 不要なレンダリング効果をオフにして、バッテリー節約と発熱を抑えます。
* [FPS]: 現在のFPSと破棄されたSTALEフレーム数を FPS/STALE 形式で表示します。理想はFPS 60以上 / STALE 0に近い値です。";

        private const string HelpSpanish = @"# Guía rápida

* La interfaz consume recursos. Oculta la interfaz mientras ves videos.

## Controles del mando

* [Trigger (Gatillo)]: selección de archivos, pulsar botones, arrastrar deslizadores y búsqueda (seek).
* [Grip (Empuñadura)] **+ movimiento de la mano:**
  * Apuntando al menú — **arrastra el panel de la interfaz** en el espacio.
  * Apuntando a una ventana abierta (Help, visor de texto, teclado en pantalla) — **arrastra esa ventana**.
  * Apuntando al video — **rota la pantalla** o orbita la esfera VR (para videos 180°/360°).
* [Stick derecho]:
  * *Arriba/Abajo:* control del volumen (cuando el rayo no está sobre las listas) o cambio de página en las carpetas.
  * *Izquierda/Derecha:* adelantar o retroceder el video (o rotación cómoda de la esfera VR en 30°).
* [Botón A (derecho) / X (izquierdo)]: Reproducir / Pausa.
* [Botón B (derecho) / Y (izquierdo)]:
  * *Pulsación corta:* ocultar / mostrar la interfaz.
  * *Mantener (3 s):* abrir el menú de salida.
* El rayo permanece en el controlador cuyo botón se pulsó por última vez (gatillo, grip, A/X, B/Y o clic del stick).
* [Pulsar el stick (Axis Click)]: centrar la vista VR o restablecer la posición de la pantalla.

## Gestor de archivos

* **Navegación:** las carpetas se muestran a la izquierda, los videos e imágenes a la derecha. Usa las flechas inferiores o el stick para cambiar de página.
* **Menú contextual:** mantén pulsado (long press) un archivo o un espacio vacío de la lista para abrir el menú: [Copy], [Cut], [Paste], [Rename], [Delete].
* **Teclado virtual:** aparece cuando se necesita introducir texto (por ejemplo, para conexiones SMB/NFS/servidores multimedia o renombrar). Si tapa los campos, se puede **agarrar con Grip y arrastrar**; la posición se conserva hasta cerrar la aplicación.
* **Fuentes:** almacenamiento local, **unidades USB**, **SMB** (carpetas compartidas de Windows; [Discover] — buscar, [Connect] — conectar), **NFS** (exportaciones NFSv3 de Linux/NAS), **UPnP** (servidores multimedia domésticos), **WebDAV**, **URL de video** directas (http/https) y **servidores multimedia Plex / Jellyfin / Emby**.
* **Carga larga:** mientras se abre una carpeta, se prepara el flujo, se comprueba MVC/ISO o se prepara el primer fotograma se muestra la ventana **[Processing...]**; se cierra al estar listo o si hay un error.

## WebDAV

* Conexión: [Directory] → [WebDAV]. Dirección: [webdav://host/path] o [webdavs://host/path] (HTTPS). Ejemplo de Yandex Disk: [webdav://webdav.yandex.ru]. La dirección también puede apuntar a un archivo: [webdav://host/path/movie.mp4] abre el archivo directamente.
* [User]/[Password]: usuario y contraseña (autenticación Basic). Para Yandex Disk y Nextcloud puedes activar [Bearer token] e introducir un token OAuth o una contraseña de aplicación.
* [Trust self-signed HTTPS]: permite un certificado no verificado en esta conexión. Solo es necesario para HTTPS con certificado autofirmado o local; para http:// normal déjalo desactivado.
* [Connect]: abre la carpeta del servidor; la navegación funciona como en el gestor de archivos normal. [Up] en la raíz del servidor vuelve al almacenamiento local.
* El video y el audio se reproducen en streaming directamente (con seek); las imágenes se guardan en una carpeta temporal con barra de progreso.
* Los últimos 4 servidores se guardan en la lista [Recent]; [X] elimina una entrada, [Clear] borra los campos de entrada (la lista [Recent] no se toca). Las contraseñas se guardan solo en el almacenamiento privado de la aplicación y nunca se muestran ni se escriben en registros.
* Las operaciones con archivos ([Copy], [Cut], [Paste], [Rename], [Delete]) funcionan en WebDAV y entre WebDAV y el almacenamiento local.
* Los archivos de texto (.txt, .md) de WebDAV se abren en el editor: se descargan a la carpeta temporal privada de la app (límite de 1 MB), se pueden editar y guardar de nuevo en el servidor con [Save].

## SSH / SFTP

* Conexión: [Directory] → [SSH / SFTP]. El perfil guarda nombre, host, puerto, usuario, SO (Windows 10/11 o Linux), autenticación (contraseña o clave privada) y sus botones de comandos.
* Contraseñas, claves privadas, frases de paso e historial de comandos se cifran con una clave de Android Keystore (AES-256-GCM) y nunca llegan a PlayerPrefs, al JSON del perfil ni a los registros. Si se pierde la clave de Keystore, los secretos no se pueden recuperar: introdúcelos de nuevo.
* Clave privada: [Private key] → elegir archivo (OpenSSH o PEM, límite 256 KB; pulsa [Allow files] si la carpeta no se puede leer). La frase de paso también se guarda en Keystore.
* La primera conexión muestra la huella SHA-256 de la clave del servidor: [Trust & connect] la guarda. Si la huella cambia, la conexión se bloquea hasta pulsar [Replace key & connect]. [Forget host key] en el perfil borra la confianza.
* [Files] abre la carpeta personal en el explorador normal (sftp://perfil/ruta): vídeo y audio en streaming con seek, imágenes y texto (txt, md) se descargan a una carpeta temporal. Funcionan [Copy], [Cut], [Paste], [Rename], [Delete] y guardar capturas en una carpeta SFTP.
* [Console] abre la consola SSH: shell PTY con salida línea a línea (^C interrumpe, Tab completa, Esc cancela). Las apps a pantalla completa (vim, htop, top) no están soportadas. [Command...] envía una línea, [History] guarda los últimos 50 comandos (cifrados), [Reconnect] reabre el shell, [Files] va al explorador.
* [Buttons] son botones de comando por perfil: etiqueta, comando y confirmación antes de ejecutar. Un perfil nuevo de Windows incluye [Shutdown PC] (shutdown /s /t 0); las plantillas añaden reinicio, cancelar apagado y bloqueo. En la consola se ejecutan con exec en la misma sesión SSH; para comandos de apagado, una conexión cortada tras enviar cuenta como éxito. En Linux, el apagado requiere sudo.
* El tiempo de conexión es de 4 segundos, así que la interfaz no se cuelga con el PC apagado. Los comandos de Windows se ejecutan con cmd o powershell (ajuste en el perfil).

## NFS

* Conexión: [Directory] → [NFS network]. Dirección: [nfs://host/export/path] o [host:/export/path], por ejemplo [nfs://192.168.1.10/mnt/media].
* Una dirección sin ruta [nfs://host] con [Connect] muestra la lista de exportaciones del servidor (MOUNT v3); elige una carpeta. [Up] sube por las carpetas hasta la lista de exportaciones y luego al almacenamiento local.
* [Discover] busca servidores NFS en la red local mediante mDNS (_nfs._tcp), si el servidor anuncia el servicio.
* [UID] y [GID] son identificadores AUTH_SYS, por defecto 0 (root/anonymous). Si la exportación usa root_squash o restringe el acceso, indica el uid/gid del usuario del servidor. NFSv3 no usa usuario ni contraseña.
* Video y audio se transmiten con seek a través del proxy local; imágenes y texto se descargan a la caché con progreso.
* [Copy], [Cut], [Paste], [Rename] y [Delete] funcionan en NFS y entre NFS y el almacenamiento local. Las últimas 4 direcciones se guardan en [Recent]; [Clear] restablece UID/GID.
* El servidor debe tener NFSv3 por TCP, rpcbind/portmapper (puerto 111) y mountd activados.

## Servidores multimedia (Plex / Jellyfin / Emby)

* [Directory] → [Media servers]. Introduce la dirección ([http://host:8096] para Jellyfin/Emby, [http://host:32400] para Plex) o pulsa [Discover LAN].
* Plex: [Plex PIN] muestra un código de 4 dígitos para https://plex.tv/link. También puedes escribir usuario y contraseña de la cuenta Plex y pulsar [Sign in]; si la cuenta usa verificación en dos pasos, usa Plex PIN.
* Jellyfin: [Quick Connect] crea un código que se aprueba en la interfaz web del servidor (Quick Connect), o inicia sesión con [User] + [Password] y [Sign in].
* Emby: inicia sesión con [User] + [Password] y [Sign in]. Quick Connect es una función de Jellyfin; Emby no lo admite.
* [Trust self-signed HTTPS] solo hace falta para direcciones HTTPS con certificado autofirmado o local (por ejemplo [https://192.168.1.10:8920] o un proxy inverso). Para http:// normal debe estar desactivado.
* Los servidores guardados se abren como carpetas: bibliotecas, Continue watching, [Search] y pósters cargados de forma diferida. [X] elimina un servidor.
* El video se reproduce directamente (Direct Play, sin transcodificación). Los subtítulos externos .srt/.ass/.vtt se cargan automáticamente. La posición se sincroniza con el servidor y localmente por nombre de archivo + tamaño.
* Los ISO 3D Blu-ray y MVC MKV se reproducen si el servidor entrega el archivo (Emby, SMB, NFS, WebDAV, local). Jellyfin no indexa archivos .iso en su biblioteca: es una limitación de Jellyfin, no del reproductor.

## URL de video

* [Directory] → [URL-video]: enlace directo a un archivo multimedia (http:// o https://), por ejemplo una cámara web, un NAS o una radio por internet.
* [Play]: el reproductor comprueba el enlace (petición HEAD) e inicia la reproducción de inmediato. El tipo de archivo se detecta por la extensión o por el tipo de respuesta: video, audio o imagen.
* Autenticación: escribe [user:pass@] en la URL o rellena [User]/[Password] (Basic auth). En ese caso el flujo pasa por un proxy local con soporte de seek.
* [Trust self-signed HTTPS]: permite un certificado no verificado (solo necesario para HTTPS con certificado autofirmado).
* http:// no lista carpetas: una URL es un solo archivo. [Up] vuelve al almacenamiento local. Se recuerdan los últimos 4 enlaces.

## Ajustes principales (columna derecha)

* [Ambient]: iluminación de fondo que reacciona a los colores del video.
* [Wrap (Projection)]: selección de la proyección de la iluminación de fondo ([Flat], [180°], [360°], [Fisheye]).
* [3D]: activa el conversor neuronal de 2D a 3D para videos normales. Tiene dos modos: [Neural] y [Motion]; [Motion] exige menos al sistema, pero solo funciona cuando hay movimiento en la escena. El estéreo nativo (Flat SBS/OU por el nombre, MVC MKV o ISO 3D Blu-ray) se detecta automáticamente y no necesita el conversor; MVC se decodifica por software y requiere margen de CPU.
* [Edge Fade / Curve]: suavizado de bordes y curvatura de pantalla para mayor comodidad. Curve se aplica a todas las pantallas planas: 2D, 2D→3D, Flat SBS/OU y MVC/3D Blu-ray; el VR esférico 180°/360° no se curva.
* [Tracks]: selección de pistas de audio y subtítulos.
* [Encrypt (Vault)]: ventana de cifrado de archivos con código PIN de 4 dígitos.

## Paneles laterales (alas)

Pulsa [Preferences/VR], [Audio] o [Visuals] para abrir los ajustes avanzados:

### Mods / Preferences (panel izquierdo)

* [Crop]: recorte automático o manual de bandas negras. Para detectarlas se necesita un fotograma claro, para que las bandas no se confundan con el fondo negro de la imagen. Si es necesario, vuelve a pulsar [Crop] o [Auto re-scan]. El recorte automático puede causar tirones de imagen.
* [VR Video]: selección del formato de video VR ([Mono]/[SBS]/[OU] para [180°] y [360°]).
* [Speed]: acelera o ralentiza el video de 0.25x a 4x.
* [Refresh Rate]: cambia la pantalla a [100 Hz] o [120 Hz] (si es compatible). [120 Hz] puede hacer la reproducción más fluida, pero junto al modo 3D Neural pueden aparecer microtirones y mayor carga en el visor. [120 Hz] también puede provocar parpadeo, especialmente en zonas claras.
* [Transparency]: transparencia del fondo. [Alpha-packed] desempaqueta la máscara SBS-fisheye empaquetada desde seis segmentos en las esquinas y franjas centrales (normalmente rojo sobre negro), en lugar de hacer una clave de color. Recorta el fondo y compone los objetos sobre el passthrough de las cámaras del visor. Los archivos con sufijo [_alpha] se detectan automáticamente. [Channel] elige Red/Green/Blue/Luma, [Invert matte] invierte el fondo, y [Matte level] con [Edge softness] ajustan el recorte. También están [Source alpha] y la clave de color.
* [Passthrough]: fondo real de las cámaras del visor (Realidad Mixta). Se activa automáticamente junto con la transparencia.

### Audio (panel derecho)

* [Spatial Audio]: sonido espacial (anclado a la pantalla).
* [EQ & Reverb]: ecualizador de 3 bandas, ajuste de reverberación y limitador para proteger de sobrecargas.
* [Master Volume]: deslizador vertical de volumen.

### 2D-3D Tweaks / Depth (panel derecho)

* Ajuste fino del 3D neuronal: intensidad de profundidad, separación de ojos (IPD), suavizado, amortiguación de movimiento.
* [Presets]: guarda hasta 3 perfiles de ajustes.
* [Eye height]: calibración manual de la altura de los ojos.
* [IPD]: distancia interpupilar 32–80 mm (64 mm es neutro). Afecta a todos los formatos estéreo: 2D→3D (escala de paralaje), VR 180°/360°, Flat SBS/OU y MVC/3D Blu-ray (desplazamiento de muestreo por ojo).

### Visuals & Filters (paneles izquierdo y derecho)

* **Corrección básica:** [Sharpening], [Saturation], [Contrast], [Gamma].
* [Kaleidoscope]: ""pliega"" el fotograma del video formando patrones de caleidoscopio.
* [Color]: aislamiento de color, [Tritone], rotación o reflejo del fotograma.
* [Hands]: aspecto en los controladores: [Off] / [Mittens] (manoplas opacas) / [Claws] (pinzas). El botón recorre los modos. Las manoplas se aprietan con el gatillo y el grip; las pinzas se cierran con el gatillo y se tensan con el grip. Las manos se dibujan sobre cualquier vídeo (incluido 2D→3D y VR 180°/360°), incluso con el panel oculto; no se usa seguimiento de manos.
* [Filters (Night)]: modos [Neon], [IR], [HDR]. Ajuste de la ""linterna"", el viñeteado y el tono global ([Hue]).

## Subtítulos

Abre [Tracks] en la columna derecha (o [Audio] → [Tracks]): ahí están las pistas, el retardo, tamaño y color, los archivos externos y el bloque AUTO SUBTITLES.

* En SUBTITLES elige [Off] o una pista: integrada, sidecar junto al video o externa/del servidor.
* [Load external subtitle  (.srt .vtt .ass .ssa .idx)] abre el explorador: .srt, .vtt, .ass, .ssa y VobSub (.idx con .sub). Las imágenes VobSub se muestran como PGS.
* En streams de red (SMB, NFS, WebDAV, HTTP/TorrServe, servidores multimedia) la extracción de pistas de texto integradas está desactivada para no frenar el video: usa un .srt externo o subtítulos automáticos. Live PGS funciona en MVC 3D ISO.
* [Subtitle delay]: desplaza los subtítulos con [-0.5], [-0.1], [+0.1], [+0.5] y [Reset]. [Subtitle scale] cambia el tamaño; los botones de color eligen el color del texto.
* [Search: Auto]: idioma de reconocimiento para los subtítulos. Alterna entre Auto (detectado por audio con el paquete en-ru-uk) o un idioma de los paquetes TinyASR instalados. Es independiente del idioma del teclado y del micrófono.
* [Generate subtitles]: crea una pista Auto (idioma) a partir de la voz del video. Funciona con archivos locales y streams de red (SMB, NFS, WebDAV, UPnP/servidores multimedia, HTTP/TorrServe); las frases aparecen mientras se procesa. Durante la tarea el botón pasa a [Cancel generating...].
* [Translate to: ...]: Original only, Русский, English, Español, Français, Italiano, Português, 日本語. [Translate] / [Translate active track] traduce los subtítulos automáticos o la pista de texto seleccionada; el idioma de origen se detecta solo y la traducción aparece de forma progresiva.
* Se traducen solo ru, en, es, fr, it, pt y ja (las parejas sin inglés pasan por inglés). [Install translation model from device] instala una carpeta de modelo del dispositivo; en→ru ya está integrado. Para otras parejas se ofrece descargar el modelo de Internet la primera vez.
* Los subtítulos de imagen PGS/VobSub no se pueden traducir. Las canciones y la música se reconocen peor; elige el idioma manualmente en [Search] en lugar de Auto.

## Vault (cifrado)

Puedes cifrar tus videos con un código de 4 dígitos.

* [Modo Live]: permite ver videos cifrados ""al vuelo"" directamente desde el disco sin crear copias temporales (inicio instantáneo).
* [Permanently]: descifrado completo del archivo con borrado del original.
* Para cifrar el video actual, pulsa el botón Encrypt, introduce un código de 4 dígitos, pulsa cifrar y vuelve a introducir el código ([Clear] borra lo introducido). El cifrado puede ser rápido ([Fast] — solo cabeceras) o completo ([Full Encryption]). El completo lleva tiempo y necesita espacio adicional del dispositivo para el descifrado ""Live"". Para simplemente ocultar archivos de miradas casuales se recomienda [Fast] (seleccionado por defecto).

## Funciones útiles

* [Resume]: si interrumpiste una película larga (más de 10 minutos), el reproductor ofrecerá continuar desde donde la dejaste. La posición se guarda por nombre de archivo + tamaño, así que el mismo archivo continúa desde cualquier fuente (local, USB, SMB, NFS, WebDAV, URL o servidor multimedia); en Plex/Jellyfin/Emby tiene prioridad la posición del servidor.
* [Auto-Play]: paso automático al siguiente video de la carpeta.
* [Follow Head]: la interfaz siempre estará ""flotando"" delante de tu vista.
* [Eco Mode]: desactiva efectos de renderizado innecesarios para ahorrar batería y reducir el calor.
* [FPS]: muestra los FPS actuales y los fotogramas descartados (STALE) en formato FPS/STALE. Lo ideal es FPS de 60 o más / STALE cercano a ""0"".";

        private const string HelpFrench = @"# Guide rapide

* L'interface consomme des ressources. Masquez l'interface pendant la lecture des vidéos.

## Commandes des manettes

* [Trigger (Gâchette)] : sélection de fichiers, appui sur les boutons, déplacement des curseurs et navigation (seek).
* [Grip (Poignée)] **+ mouvement de la main :**
  * En visant le menu — **déplace le panneau d'interface** dans l'espace.
  * En visant une fenêtre ouverte (Help, visionneuse de texte, clavier à l'écran) — **déplace cette fenêtre**.
  * En visant la vidéo — **fait pivoter l'écran** ou orbite autour de la sphère VR (pour les vidéos 180°/360°).
* [Stick droit] :
  * *Haut/Bas :* réglage du volume (quand le rayon n'est pas sur les listes) ou changement de page dans les dossiers.
  * *Gauche/Droite :* avance ou retour de la vidéo (ou rotation confortable de la sphère VR par 30°).
* [Bouton A (droit) / X (gauche)] : Lecture / Pause.
* [Bouton B (droit) / Y (gauche)] :
  * *Appui court :* masquer / afficher l'interface.
  * *Maintien (3 s) :* ouvrir le menu de sortie.
* Le rayon reste sur le contrôleur dont un bouton a été pressé en dernier (gâchette, grip, A/X, B/Y ou clic du stick).
* [Clic sur le stick (Axis Click)] : centrer la vue VR ou réinitialiser la position de l'écran.

## Gestionnaire de fichiers

* **Navigation :** les dossiers s'affichent à gauche, les vidéos et images à droite. Utilisez les flèches du bas ou le stick pour changer de page.
* **Menu contextuel :** faites un **appui long** sur un fichier ou sur un espace vide de la liste pour ouvrir le menu : [Copy], [Cut], [Paste], [Rename], [Delete].
* **Clavier virtuel :** apparaît lorsqu'une saisie de texte est nécessaire (par exemple pour les connexions SMB/NFS/serveurs multimédia ou le renommage). S'il masque les champs, il peut être **saisi avec Grip et déplacé** ; sa position est conservée jusqu'à la fermeture de l'application.
* **Sources :** stockage local, **clés USB**, **SMB** (partages réseau Windows ; [Discover] — rechercher, [Connect] — connecter), **NFS** (exports NFSv3 Linux/NAS), **UPnP** (serveurs multimédia domestiques), **WebDAV**, **URL vidéo** directes (http/https) et **serveurs multimédia Plex / Jellyfin / Emby**.
* **Chargement long :** une fenêtre **[Processing...]** s'affiche pendant l'ouverture d'un dossier, la préparation du flux, la vérification MVC/ISO et la préparation de la première image ; elle se ferme dès que la lecture est prête ou en cas d'erreur.

## WebDAV

* Connexion : [Directory] → [WebDAV]. Adresse : [webdav://host/path] ou [webdavs://host/path] (HTTPS). Exemple Yandex Disk : [webdav://webdav.yandex.ru]. L'adresse peut aussi pointer vers un fichier : [webdav://host/path/movie.mp4] ouvre directement le fichier.
* [User]/[Password] : identifiant et mot de passe (authentification Basic). Pour Yandex Disk et Nextcloud, vous pouvez activer [Bearer token] et saisir un jeton OAuth ou un mot de passe d'application.
* [Trust self-signed HTTPS] : autorise un certificat non vérifié pour cette connexion. Nécessaire uniquement pour HTTPS avec un certificat auto-signé ou local ; pour un http:// normal, laissez-le désactivé.
* [Connect] : ouvre le dossier du serveur ; la navigation fonctionne comme dans le gestionnaire de fichiers habituel. [Up] à la racine du serveur ramène au stockage local.
* La vidéo et l'audio sont diffusés en direct (avec seek) ; les images sont mises en mémoire tampon dans un dossier temporaire avec une barre de progression.
* Les 4 derniers serveurs sont mémorisés dans la liste [Recent] ; [X] supprime une entrée, [Clear] efface les champs de saisie (la liste [Recent] n'est pas modifiée). Les mots de passe restent dans le stockage privé de l'application et ne sont jamais affichés ni journalisés.
* Les opérations sur les fichiers ([Copy], [Cut], [Paste], [Rename], [Delete]) fonctionnent sur WebDAV et entre WebDAV et le stockage local.
* Les fichiers texte (.txt, .md) de WebDAV s'ouvrent dans l'éditeur : ils sont téléchargés dans le dossier temporaire privé de l'app (limite de 1 Mo), modifiables puis renvoyés vers le serveur avec [Save].

## SSH / SFTP

* Connexion : [Directory] → [SSH / SFTP]. Le profil stocke nom, hôte, port, utilisateur, OS (Windows 10/11 ou Linux), authentification (mot de passe ou clé privée) et ses boutons de commande.
* Mots de passe, clés privées, phrases secrètes et historique des commandes sont chiffrés par une clé Android Keystore (AES-256-GCM) et n'apparaissent jamais dans PlayerPrefs, le JSON des profils ou les journaux. Si la clé Keystore est perdue, les secrets ne sont pas récupérables : ressaisissez-les.
* Clé privée : [Private key] → choisir un fichier (OpenSSH ou PEM, limite 256 Ko ; appuyez sur [Allow files] si le dossier est illisible). La phrase secrète est aussi stockée dans Keystore.
* La première connexion affiche l'empreinte SHA-256 de la clé du serveur : [Trust & connect] l'enregistre. Si l'empreinte change, la connexion est bloquée jusqu'à [Replace key & connect]. [Forget host key] dans le profil efface la confiance.
* [Files] ouvre le dossier personnel dans l'explorateur habituel (sftp://profil/chemin) : vidéo et audio en streaming avec seek, images et texte (txt, md) téléchargés dans un dossier temporaire. [Copy], [Cut], [Paste], [Rename], [Delete] et l'enregistrement de captures dans un dossier SFTP fonctionnent.
* [Console] ouvre la console SSH : shell PTY, sortie ligne par ligne (^C interrompt, Tab complète, Esc annule). Les applications plein écran (vim, htop, top) ne sont pas prises en charge. [Command...] envoie une ligne, [History] garde les 50 dernières commandes (chiffrées), [Reconnect] rouvre le shell, [Files] passe à l'explorateur.
* [Buttons] sont des boutons de commande par profil : libellé, commande, confirmation avant exécution. Un nouveau profil Windows contient [Shutdown PC] (shutdown /s /t 0) ; les modèles ajoutent redémarrage, annulation d'arrêt et verrouillage. Dans la console, ils s'exécutent via exec sur la même session SSH ; pour les commandes d'arrêt, une connexion coupée après envoi compte comme un succès. Sous Linux, l'arrêt nécessite sudo.
* Le délai de connexion est de 4 secondes : l'interface ne gèle pas si le PC est éteint. Les commandes Windows passent par cmd ou powershell (choix dans le profil).

## NFS

* Connexion : [Directory] → [NFS network]. Adresse : [nfs://host/export/path] ou [host:/export/path], par exemple [nfs://192.168.1.10/mnt/media].
* Une adresse sans chemin [nfs://host] avec [Connect] liste les exports du serveur (MOUNT v3) ; choisissez un dossier. [Up] remonte les dossiers jusqu'à la liste des exports, puis au stockage local.
* [Discover] recherche les serveurs NFS du réseau local via mDNS (_nfs._tcp), si le serveur annonce le service.
* [UID] et [GID] sont les identifiants AUTH_SYS, par défaut 0 (root/anonymous). Si l'export utilise root_squash ou restreint l'accès, indiquez l'uid/gid de l'utilisateur du serveur. NFSv3 n'utilise ni identifiant ni mot de passe.
* Vidéo et audio sont diffusés avec seek via le proxy local ; images et textes sont mis en cache avec progression.
* [Copy], [Cut], [Paste], [Rename] et [Delete] fonctionnent sur NFS et entre NFS et le stockage local. Les 4 dernières adresses sont gardées dans [Recent] ; [Clear] réinitialise UID/GID.
* Le serveur doit activer NFSv3 sur TCP, rpcbind/portmapper (port 111) et mountd.

## Serveurs multimédia (Plex / Jellyfin / Emby)

* [Directory] → [Media servers]. Saisissez l'adresse ([http://host:8096] pour Jellyfin/Emby, [http://host:32400] pour Plex) ou appuyez sur [Discover LAN].
* Plex : [Plex PIN] affiche un code à 4 chiffres pour https://plex.tv/link. Vous pouvez aussi saisir identifiant et mot de passe du compte Plex puis [Sign in] ; si le compte utilise la double authentification, utilisez Plex PIN.
* Jellyfin : [Quick Connect] crée un code à approuver dans l'interface web du serveur (Quick Connect), ou connectez-vous avec [User] + [Password] et [Sign in].
* Emby : connectez-vous avec [User] + [Password] et [Sign in]. Quick Connect est une fonction Jellyfin ; Emby ne le prend pas en charge.
* [Trust self-signed HTTPS] n'est nécessaire que pour une adresse HTTPS avec certificat auto-signé ou local (par exemple [https://192.168.1.10:8920] ou un reverse-proxy). Pour un http:// normal, laissez-le désactivé.
* Les serveurs enregistrés s'ouvrent comme des dossiers : bibliothèques, Continue watching, [Search] et affiches chargées à la demande. [X] supprime un serveur.
* La vidéo est lue directement (Direct Play, sans transcodage). Les sous-titres externes .srt/.ass/.vtt sont chargés automatiquement. La position est synchronisée avec le serveur et localement par nom de fichier + taille.
* Les ISO 3D Blu-ray et MVC MKV se lisent si le serveur fournit le fichier (Emby, SMB, NFS, WebDAV, local). Jellyfin n'indexe pas les fichiers .iso dans sa bibliothèque : c'est une limite de Jellyfin, pas du lecteur.

## URL vidéo

* [Directory] → [URL-video] : lien direct vers un fichier média (http:// ou https://), par exemple une webcam, un NAS ou une radio internet.
* [Play] : le lecteur vérifie le lien (requête HEAD) et lance la lecture immédiatement. Le type de fichier est détecté par l'extension ou le type de réponse : vidéo, audio ou image.
* Authentification : insérez [user:pass@] dans l'URL ou remplissez [User]/[Password] (auth Basic). Dans ce cas, le flux passe par un proxy local avec gestion du seek.
* [Trust self-signed HTTPS] : autorise un certificat non vérifié (nécessaire uniquement pour HTTPS avec certificat auto-signé).
* http:// ne liste pas les dossiers : une URL correspond à un seul fichier. [Up] ramène au stockage local. Les 4 derniers liens sont mémorisés.

## Réglages principaux (colonne de droite)

* [Ambient] : éclairage d'ambiance réagissant aux couleurs de la vidéo.
* [Wrap (Projection)] : choix de la projection de l'éclairage d'ambiance ([Flat], [180°], [360°], [Fisheye]).
* [3D] : active le convertisseur neuronal 2D vers 3D pour les vidéos ordinaires. Deux modes — [Neural] et [Motion] ; [Motion] sollicite moins le système mais ne fonctionne que s'il y a du mouvement dans l'image. La stéréo native (Flat SBS/OU d'après le nom, MVC MKV ou ISO 3D Blu-ray) est détectée automatiquement et n'a pas besoin du convertisseur ; MVC est décodé en logiciel et demande une marge CPU.
* [Edge Fade / Curve] : adoucissement des bords et courbure de l'écran pour le confort. Curve s'applique à tous les écrans plats : 2D, 2D→3D, Flat SBS/OU et MVC/3D Blu-ray ; la VR sphérique 180°/360° n'est pas courbée.
* [Tracks] : sélection des pistes audio et des sous-titres.
* [Encrypt (Vault)] : fenêtre de chiffrement des fichiers avec code PIN à 4 chiffres.

## Panneaux latéraux (ailes)

Appuyez sur [Preferences/VR], [Audio] ou [Visuals] pour ouvrir les réglages avancés :

### Mods / Preferences (panneau de gauche)

* [Crop] : recadrage automatique ou manuel des bandes noires. Un cadre lumineux est nécessaire pour les détecter, afin qu'elles ne se confondent pas avec le fond noir de l'image. Au besoin, réappuyez sur [Crop] ou [Auto re-scan]. Le recadrage automatique peut provoquer des saccades.
* [VR Video] : choix du format de vidéo VR ([Mono]/[SBS]/[OU] pour [180°] et [360°]).
* [Speed] : accélère ou ralentit la vidéo de 0.25x à 4x.
* [Refresh Rate] : passe l'écran en [100 Hz] ou [120 Hz] (si pris en charge). [120 Hz] peut rendre la lecture plus fluide, mais combiné au mode 3D Neural, des micro-saccades et une charge accrue du casque peuvent apparaître. [120 Hz] peut aussi provoquer du scintillement, surtout dans les zones claires.
* [Transparency] : transparence du fond. [Alpha-packed] déballe la matte SBS-fisheye empaquetée depuis six segments dans les coins et les bandes centrales (généralement rouge sur noir), au lieu d'une incrustation par couleur. Il découpe l'arrière-plan et compose les objets sur le passthrough des caméras du casque. Les fichiers avec suffixe [_alpha] sont détectés automatiquement. [Channel] choisit Red/Green/Blue/Luma, [Invert matte] inverse le fond, [Matte level] et [Edge softness] règlent la découpe. [Source alpha] et la clé couleur restent disponibles.
* [Passthrough] : arrière-plan réel des caméras du casque (Réalité Mixte). Activé automatiquement avec la transparence.

### Audio (panneau de droite)

* [Spatial Audio] : son spatialisé (lié à l'écran).
* [EQ & Reverb] : égaliseur 3 bandes, réglage de la réverbération et limiteur de protection contre les surcharges.
* [Master Volume] : curseur de volume vertical.

### 2D-3D Tweaks / Depth (panneau de droite)

* Réglage fin du 3D neuronal : force de la profondeur, écartement des yeux (IPD), lissage, amortissement du mouvement.
* [Presets] : enregistre jusqu'à 3 profils de réglages.
* [Eye height] : calibration manuelle de la hauteur des yeux.
* [IPD] : distance interpupillaire 32–80 mm (64 mm = neutre). Influence tous les formats stéréo : 2D→3D (échelle de parallaxe), VR 180°/360°, Flat SBS/OU et MVC/3D Blu-ray (décalage d'échantillonnage par œil).

### Visuals & Filters (panneaux gauche et droit)

* **Correction de base :** [Sharpening], [Saturation], [Contrast], [Gamma].
* [Kaleidoscope] : ""plie"" l'image vidéo pour former des motifs de kaléidoscope.
* [Color] : isolation de couleur, [Tritone], rotation ou miroir de l'image.
* [Hands] : apparence sur les contrôleurs : [Off] / [Mittens] (moufles opaques) / [Claws] (pinces). Le bouton fait défiler les modes. Les moufles se serrent avec la gâchette et le grip ; les pinces se referment avec la gâchette et se bandent avec le grip. Les mains s'affichent par-dessus toute vidéo (y compris 2D→3D et VR 180°/360°), même panneau masqué ; aucun suivi des mains n'est utilisé.
* [Filters (Night)] : modes [Neon], [IR], [HDR]. Réglage de la ""lampe torche"", du vignettage et de la teinte globale ([Hue]).

## Sous-titres

Ouvrez [Tracks] dans la colonne de droite (ou [Audio] → [Tracks]) : pistes, décalage, taille et couleur, fichiers externes et bloc AUTO SUBTITLES.

* Dans SUBTITLES choisissez [Off] ou une piste : intégrée, sidecar à côté de la vidéo ou externe/serveur.
* [Load external subtitle  (.srt .vtt .ass .ssa .idx)] ouvre le navigateur : .srt, .vtt, .ass, .ssa et VobSub (.idx avec .sub). Les images VobSub s'affichent comme des PGS.
* Sur les flux réseau (SMB, NFS, WebDAV, HTTP/TorrServe, serveurs multimédias), l'extraction des pistes texte intégrées est désactivée pour ne pas ralentir la vidéo : utilisez un .srt externe ou les sous-titres automatiques. Le Live PGS fonctionne pour MVC 3D ISO.
* [Subtitle delay] : décalage avec [-0.5], [-0.1], [+0.1], [+0.5] et [Reset]. [Subtitle scale] règle la taille ; les boutons de couleur choisissent la couleur du texte.
* [Search: Auto] : langue de reconnaissance des sous-titres. Bascule entre Auto (détecté par l'audio avec le pack en-ru-uk) et une langue des packs TinyASR installés. Réglage indépendant de la langue du clavier et du micro.
* [Generate subtitles] : crée une piste Auto (langue) à partir de la voix de la vidéo. Fonctionne pour les fichiers locaux et les flux réseau (SMB, NFS, WebDAV, UPnP/serveurs multimédias, HTTP/TorrServe) ; les phrases apparaissent pendant le traitement. Pendant la tâche le bouton devient [Cancel generating...].
* [Translate to: ...] : Original only, Русский, English, Español, Français, Italiano, Português, 日本語. [Translate] / [Translate active track] traduit les sous-titres automatiques ou la piste texte sélectionnée ; la langue source est détectée automatiquement et la traduction s'affiche progressivement.
* Seuls ru, en, es, fr, it, pt et ja sont traduisibles (les paires sans anglais passent par l'anglais). [Install translation model from device] installe un dossier de modèle depuis l'appareil ; en→ru est intégré. Pour les autres paires, le modèle est proposé au téléchargement lors de la première utilisation.
* Les sous-titres image PGS/VobSub ne peuvent pas être traduits. Les chansons et la musique sont moins bien reconnues ; choisissez la langue manuellement dans [Search] au lieu de Auto.

## Vault (chiffrement)

Vous pouvez chiffrer vos vidéos avec un code à 4 chiffres.

* [Mode Live] : permet de regarder les vidéos chiffrées ""à la volée"" directement depuis le disque, sans créer de copies temporaires (lancement instantané).
* [Permanently] : déchiffrement complet du fichier avec suppression de l'original.
* Pour chiffrer la vidéo actuelle, appuyez sur le bouton Encrypt, saisissez un code à 4 chiffres, appuyez sur chiffrer, puis ressaisissez le code ([Clear] efface la saisie). Le chiffrement peut être rapide ([Fast] — en-têtes seulement) ou complet ([Full Encryption]). Le complet prend du temps et exige de l'espace supplémentaire sur l'appareil pour le déchiffrement ""Live"". Pour simplement masquer les fichiers des regards indiscrets, [Fast] est recommandé (sélectionné par défaut).

## Fonctions utiles

* [Resume] : si vous avez interrompu un long film (plus de 10 minutes), le lecteur propose de reprendre là où vous vous êtes arrêté. La position est enregistrée par nom de fichier + taille, donc le même fichier reprend depuis n'importe quelle source (local, USB, SMB, NFS, WebDAV, URL ou serveur multimédia) ; pour Plex/Jellyfin/Emby la position du serveur est prioritaire.
* [Auto-Play] : passage automatique à la vidéo suivante du dossier.
* [Follow Head] : l'interface reste toujours ""flottante"" devant votre regard.
* [Eco Mode] : désactive les effets de rendu superflus pour économiser la batterie et limiter la chauffe.
* [FPS] : affiche les FPS actuels et le nombre d'images abandonnées (STALE) au format FPS/STALE. Idéalement, FPS doit être de 60 ou plus / STALE proche de ""0"".";

        private const string HelpItalian = @"# Guida rapida

* L'interfaccia consuma risorse. Nascondi l'interfaccia mentre guardi i video.

## Comandi dei controller

* [Trigger (Grilletto)]: selezione dei file, pressione dei pulsanti, trascinamento dei cursori e avanzamento (seek).
* [Grip (Impugnatura)] **+ movimento della mano:**
  * Puntando sul menu — **trascina il pannello dell'interfaccia** nello spazio.
  * Puntando su una finestra aperta (Help, visualizzatore di testo, tastiera a schermo) — **trascina quella finestra**.
  * Puntando sul video — **ruota lo schermo** o orbita attorno alla sfera VR (per video 180°/360°).
* [Stick destro]:
  * *Su/Giù:* regolazione del volume (quando il raggio non è sulle liste) o scorrimento delle pagine nelle cartelle.
  * *Sinistra/Destra:* avanzamento o riavvolgimento del video (o comoda rotazione della sfera VR di 30°).
* [Pulsante A (destro) / X (sinistro)]: Riproduci / Pausa.
* [Pulsante B (destro) / Y (sinistro)]:
  * *Pressione breve:* nascondi / mostra l'interfaccia.
  * *Tenuta premuto (3 s):* apri il menu di uscita.
* Il raggio resta sul controller il cui pulsante è stato premuto per ultimo (grilletto, grip, A/X, B/Y o clic dello stick).
* [Pressione dello stick (Axis Click)]: centra la vista VR o azzera la posizione dello schermo.

## Gestore file

* **Navigazione:** le cartelle sono mostrate a sinistra, i video e le immagini a destra. Usa le frecce in basso o lo stick per sfogliare le pagine.
* **Menu contestuale:** tieni premuto (long press) su un file o su uno spazio vuoto dell'elenco per aprire il menu: [Copy], [Cut], [Paste], [Rename], [Delete].
* **Tastiera virtuale:** compare quando è necessario digitare del testo (ad esempio per connessioni SMB/NFS/server multimediali o rinomina). Se copre i campi, si può **afferrare con Grip e trascinare**; la posizione resta fino alla chiusura dell'app.
* **Sorgenti:** archivio locale, **unità USB**, **SMB** (cartelle condivise Windows; [Discover] — ricerca, [Connect] — connessione), **NFS** (export NFSv3 Linux/NAS), **UPnP** (server multimediali domestici), **WebDAV**, **URL video** diretti (http/https) e **server multimediali Plex / Jellyfin / Emby**.
* **Caricamento lungo:** durante l'apertura di una cartella, la preparazione dello stream, il controllo MVC/ISO e il primo fotogramma viene mostrata la finestra **[Processing...]**; si chiude quando la riproduzione è pronta o in caso di errore.

## WebDAV

* Connessione: [Directory] → [WebDAV]. Indirizzo: [webdav://host/path] oppure [webdavs://host/path] (HTTPS). Esempio Yandex Disk: [webdav://webdav.yandex.ru]. L'indirizzo può anche puntare a un file: [webdav://host/path/movie.mp4] apre direttamente il file.
* [User]/[Password]: utente e password (autenticazione Basic). Per Yandex Disk e Nextcloud puoi attivare [Bearer token] e inserire un token OAuth o una password di app.
* [Trust self-signed HTTPS]: consente un certificato non verificato per questa connessione. Serve solo per HTTPS con certificato autofirmato o locale; per un normale http:// lascialo disattivato.
* [Connect]: apre la cartella del server; la navigazione funziona come nel normale gestore file. [Up] alla radice del server riporta all'archivio locale.
* Video e audio vengono riprodotti in streaming direttamente (con seek); le immagini vengono messe in buffer in una cartella temporanea con barra di avanzamento.
* Gli ultimi 4 server vengono salvati nell'elenco [Recent]; [X] rimuove una voce, [Clear] cancella i campi di inserimento (l'elenco [Recent] resta invariato). Le password restano nell'archivio privato dell'app e non vengono mai mostrate né scritte nei log.
* Le operazioni sui file ([Copy], [Cut], [Paste], [Rename], [Delete]) funzionano su WebDAV e tra WebDAV e l'archivio locale.
* I file di testo (.txt, .md) da WebDAV si aprono nell'editor: vengono scaricati nella cartella temporanea privata dell'app (limite 1 MB), si possono modificare e salvare di nuovo sul server con [Save].

## SSH / SFTP

* Connessione: [Directory] → [SSH / SFTP]. Il profilo salva nome, host, porta, utente, OS (Windows 10/11 o Linux), autenticazione (password o chiave privata) e i suoi pulsanti di comando.
* Password, chiavi private, passphrase e cronologia dei comandi sono cifrate con una chiave Android Keystore (AES-256-GCM) e non finiscono mai in PlayerPrefs, nel JSON dei profili o nei log. Se la chiave Keystore si perde, i segreti non sono recuperabili: vanno reinseriti.
* Chiave privata: [Private key] → scegli un file (OpenSSH o PEM, limite 256 KB; premi [Allow files] se la cartella non è leggibile). Anche la passphrase è salvata in Keystore.
* La prima connessione mostra l'impronta SHA-256 della chiave del server: [Trust & connect] la salva. Se l'impronta cambia, la connessione resta bloccata finché non premi [Replace key & connect]. [Forget host key] nel profilo cancella la fiducia.
* [Files] apre la cartella home nel browser abituale (sftp://profilo/percorso): video e audio in streaming con seek, immagini e testo (txt, md) scaricati in una cartella temporanea. Funzionano [Copy], [Cut], [Paste], [Rename], [Delete] e il salvataggio degli screenshot in una cartella SFTP.
* [Console] apre la console SSH: shell PTY con output riga per riga (^C interrompe, Tab completa, Esc annulla). Le app a schermo intero (vim, htop, top) non sono supportate. [Command...] invia una riga, [History] conserva gli ultimi 50 comandi (cifrati), [Reconnect] riapre la shell, [Files] passa al browser.
* [Buttons] sono pulsanti di comando per profilo: etichetta, comando, conferma prima dell'esecuzione. Un nuovo profilo Windows include [Shutdown PC] (shutdown /s /t 0); i modelli aggiungono riavvio, annulla spegnimento e blocco. Nella console vengono eseguiti con exec sulla stessa sessione SSH; per i comandi di spegnimento una connessione caduta dopo l'invio conta come successo. Su Linux lo spegnimento richiede sudo.
* Il timeout di connessione è di 4 secondi: l'interfaccia non si blocca con il PC spento. I comandi Windows passano da cmd o powershell (impostazione nel profilo).

## NFS

* Connessione: [Directory] → [NFS network]. Indirizzo: [nfs://host/export/path] o [host:/export/path], ad esempio [nfs://192.168.1.10/mnt/media].
* Un indirizzo senza percorso [nfs://host] con [Connect] elenca gli export del server (MOUNT v3); scegli una cartella. [Up] risale le cartelle fino all'elenco export e poi all'archivio locale.
* [Discover] cerca server NFS sulla rete locale tramite mDNS (_nfs._tcp), se il server annuncia il servizio.
* [UID] e [GID] sono identificatori AUTH_SYS, predefiniti 0 (root/anonymous). Se l'export usa root_squash o limita l'accesso, inserisci uid/gid dell'utente del server. NFSv3 non usa login né password.
* Video e audio vengono riprodotti in streaming con seek tramite proxy locale; immagini e testo vengono scaricati nella cache con avanzamento.
* [Copy], [Cut], [Paste], [Rename] e [Delete] funzionano su NFS e tra NFS e archivio locale. Gli ultimi 4 indirizzi restano in [Recent]; [Clear] azzera UID/GID.
* Sul server devono essere attivi NFSv3 su TCP, rpcbind/portmapper (porta 111) e mountd.

## Server multimediali (Plex / Jellyfin / Emby)

* [Directory] → [Media servers]. Inserisci l'indirizzo ([http://host:8096] per Jellyfin/Emby, [http://host:32400] per Plex) o premi [Discover LAN].
* Plex: [Plex PIN] mostra un codice di 4 cifre per https://plex.tv/link. Puoi anche inserire login e password dell'account Plex e premere [Sign in]; se l'account usa la verifica in due passaggi, usa Plex PIN.
* Jellyfin: [Quick Connect] crea un codice da approvare nell'interfaccia web del server (Quick Connect), oppure accedi con [User] + [Password] e [Sign in].
* Emby: accedi con [User] + [Password] e [Sign in]. Quick Connect è una funzione di Jellyfin; Emby non lo supporta.
* [Trust self-signed HTTPS] serve solo per indirizzi HTTPS con certificato autofirmato o locale (ad esempio [https://192.168.1.10:8920] o un reverse proxy). Per un normale http:// lascialo disattivato.
* I server salvati si aprono come cartelle: librerie, Continue watching, [Search] e poster caricati in modo differito. [X] rimuove un server.
* Il video viene riprodotto direttamente (Direct Play, senza transcodifica). I sottotitoli esterni .srt/.ass/.vtt vengono caricati automaticamente. La posizione è sincronizzata con il server e in locale per nome file + dimensione.
* ISO 3D Blu-ray e MKV MVC si riproducono se il server fornisce il file (Emby, SMB, NFS, WebDAV, locale). Jellyfin non indicizza i file .iso nella libreria: è un limite di Jellyfin, non del player.

## URL video

* [Directory] → [URL-video]: link diretto a un file multimediale (http:// o https://), ad esempio una webcam, un NAS o una radio internet.
* [Play]: il player verifica il link (richiesta HEAD) e avvia subito la riproduzione. Il tipo di file è rilevato dall'estensione o dal tipo di risposta: video, audio o immagine.
* Autenticazione: inserisci [user:pass@] nell'URL oppure compila [User]/[Password] (Basic auth). In tal caso il flusso passa per un proxy locale con supporto del seek.
* [Trust self-signed HTTPS]: consente un certificato non verificato (serve solo per HTTPS con certificato autofirmato).
* http:// non elenca le cartelle: un URL è un singolo file. [Up] riporta all'archivio locale. Vengono memorizzati gli ultimi 4 link.

## Impostazioni principali (colonna destra)

* [Ambient]: illuminazione di sfondo che reagisce ai colori del video.
* [Wrap (Projection)]: scelta della proiezione dell'illuminazione di sfondo ([Flat], [180°], [360°], [Fisheye]).
* [3D]: attiva il convertitore neurale da 2D a 3D per i video normali. Ha due modalità — [Neural] e [Motion]; [Motion] impegna meno il sistema ma funziona solo se nell'inquadratura c'è movimento. Lo stereo nativo (Flat SBS/OU dal nome file, MVC MKV o ISO 3D Blu-ray) viene rilevato automaticamente e non richiede il convertitore; MVC è decodificato via software e richiede margine di CPU.
* [Edge Fade / Curve]: smussatura dei bordi e curvatura dello schermo per il comfort. Curve si applica a tutti gli schermi piatti: 2D, 2D→3D, Flat SBS/OU e MVC/3D Blu-ray; la VR sferica 180°/360° non viene curvata.
* [Tracks]: selezione delle tracce audio e dei sottotitoli.
* [Encrypt (Vault)]: finestra di cifratura dei file con PIN a 4 cifre.

## Pannelli laterali (ali)

Premi [Preferences/VR], [Audio] o [Visuals] per aprire le impostazioni avanzate:

### Mods / Preferences (pannello sinistro)

* [Crop]: taglio automatico o manuale delle barre nere. Per rilevarle serve un fotogramma chiaro, affinché le barre non si confondano con lo sfondo nero dell'immagine. Se serve, premi di nuovo [Crop] o [Auto re-scan]. Il taglio automatico può causare scatti dell'immagine.
* [VR Video]: scelta del formato video VR ([Mono]/[SBS]/[OU] per [180°] e [360°]).
* [Speed]: accelera o rallenta il video da 0.25x a 4x.
* [Refresh Rate]: porta il display a [100 Hz] o [120 Hz] (se supportato). [120 Hz] può rendere la riproduzione più fluida, ma insieme alla modalità 3D Neural possono comparire microscatti e maggiore carico sul visore. [120 Hz] può anche provocare sfarfallio, specialmente nelle zone chiare.
* [Transparency]: trasparenza dello sfondo. [Alpha-packed] estrae la matte SBS-fisheye impacchettata da sei segmenti negli angoli e nelle bande centrali (di solito rosso su nero), invece di fare una chiave colore. Ritaglia lo sfondo e compose gli oggetti sul passthrough delle fotocamere del visore. I file con suffisso [_alpha] vengono rilevati automaticamente. [Channel] sceglie Red/Green/Blue/Luma, [Invert matte] inverte lo sfondo, [Matte level] ed [Edge softness] regolano il ritaglio. Restano disponibili [Source alpha] e la chiave colore.
* [Passthrough]: sfondo reale dalle fotocamere del visore (Mixed Reality). Si attiva automaticamente con la trasparenza.

### Audio (pannello destro)

* [Spatial Audio]: audio spaziale (vincolato allo schermo).
* [EQ & Reverb]: equalizzatore a 3 bande, regolazione del riverbero e limiter di protezione dai sovraccarichi.
* [Master Volume]: cursore verticale del volume.

### 2D-3D Tweaks / Depth (pannello destro)

* Regolazione fine del 3D neurale: intensità della profondità, distanza oculare (IPD), smussatura, smorzamento del movimento.
* [Presets]: salva fino a 3 profili di impostazioni.
* [Eye height]: calibrazione manuale dell'altezza degli occhi.
* [IPD]: distanza interpupillare 32–80 mm (64 mm = neutro). Influenza tutti i formati stereo: 2D→3D (scala del parallasse), VR 180°/360°, Flat SBS/OU e MVC/3D Blu-ray (spostamento del campionamento per occhio).

### Visuals & Filters (pannelli sinistro e destro)

* **Correzione base:** [Sharpening], [Saturation], [Contrast], [Gamma].
* [Kaleidoscope]: ""ripiega"" il fotogramma video creando motivi a caleidoscopio.
* [Color]: isolamento del colore, [Tritone], rotazione o specchiatura del fotogramma.
* [Hands]: aspetto sui controller: [Off] / [Mittens] (muffole opache) / [Claws] (chele a pinza). Il pulsante scorre le modalità. Le muffole si stringono con grilletto e grip; le chele scattano col grilletto e si tendono col grip. Le mani sono disegnate sopra qualsiasi video (inclusi 2D→3D e VR 180°/360°), anche a pannello nascosto; non viene usato il tracciamento delle mani.
* [Filters (Night)]: modalità [Neon], [IR], [HDR]. Regolazione della ""torcia"", della vignettatura e della tinta globale ([Hue]).

## Sottotitoli

Apri [Tracks] nella colonna destra (o [Audio] → [Tracks]): tracce, ritardo, dimensione e colore, file esterni e blocco AUTO SUBTITLES.

* In SUBTITLES scegli [Off] o una traccia: integrata, sidecar accanto al video o esterna/del server.
* [Load external subtitle  (.srt .vtt .ass .ssa .idx)] apre il browser: .srt, .vtt, .ass, .ssa e VobSub (.idx con .sub). Le immagini VobSub vengono mostrate come PGS.
* Sui flussi di rete (SMB, NFS, WebDAV, HTTP/TorrServe, server multimediali) l'estrazione delle tracce di testo integrate è disattivata per non rallentare il video: usa un .srt esterno o i sottotitoli automatici. Il Live PGS funziona per MVC 3D ISO.
* [Subtitle delay]: sposta i sottotitoli con [-0.5], [-0.1], [+0.1], [+0.5] e [Reset]. [Subtitle scale] regola la dimensione; i pulsanti colorati scelgono il colore del testo.
* [Search: Auto]: lingua di riconoscimento per i sottotitoli. Passa tra Auto (rilevata dall'audio con il pacchetto en-ru-uk) e una lingua dei pacchetti TinyASR installati. Impostazione indipendente dalla lingua di tastiera e microfono.
* [Generate subtitles]: crea una traccia Auto (lingua) dalla voce del video. Funziona con file locali e flussi di rete (SMB, NFS, WebDAV, UPnP/server multimediali, HTTP/TorrServe); le frasi compaiono durante l'elaborazione. Durante il lavoro il pulsante diventa [Cancel generating...].
* [Translate to: ...]: Original only, Русский, English, Español, Français, Italiano, Português, 日本語. [Translate] / [Translate active track] traduce i sottotitoli automatici o la traccia di testo selezionata; la lingua di origine viene rilevata automaticamente e la traduzione appare in modo progressivo.
* Si traducono solo ru, en, es, fr, it, pt e ja (le coppie senza inglese passano dall'inglese). [Install translation model from device] installa una cartella modello dal dispositivo; en→ru è integrato. Per le altre coppie il modello viene proposto per il download al primo uso.
* I sottotitoli immagine PGS/VobSub non si possono tradurre. Canzoni e musica vengono riconosciute peggio; scegli la lingua manualmente in [Search] invece di Auto.

## Vault (cifratura)

Puoi cifrare i tuoi video con un codice a 4 cifre.

* [Modalità Live]: permette di guardare i video cifrati ""al volo"" direttamente dal disco senza creare copie temporanee (avvio immediato).
* [Permanently]: decifratura completa del file con eliminazione dell'originale.
* Per cifrare il video corrente premi il pulsante Encrypt, inserisci un codice a 4 cifre, premi cifra, poi reinserisci lo stesso codice ([Clear] cancella l'input). La cifratura può essere veloce ([Fast] — solo intestazioni) o completa ([Full Encryption]). Quella completa richiede tempo e spazio aggiuntivo sul dispositivo per la decifratura ""Live"". Per nascondere semplicemente i file da sguardi casuali è consigliato [Fast] (selezionato per impostazione predefinita).

## Funzioni utili

* [Resume]: se hai interrotto un film lungo (oltre 10 minuti), il player propone di riprendere dal punto in cui eri rimasto. La posizione è salvata per nome file + dimensione, quindi lo stesso file riprende da qualsiasi sorgente (locale, USB, SMB, NFS, WebDAV, URL o server multimediale); per Plex/Jellyfin/Emby ha priorità la posizione del server.
* [Auto-Play]: passaggio automatico al video successivo della cartella.
* [Follow Head]: l'interfaccia resterà sempre ""sospesa"" davanti al tuo sguardo.
* [Eco Mode]: disattiva gli effetti di rendering superflui per risparmiare batteria e ridurre il calore.
* [FPS]: mostra gli FPS attuali e i fotogrammi scartati (STALE) nel formato FPS/STALE. L'ideale è FPS 60 o più / STALE vicino a ""0"".";

        private const string HelpPortugueseBr = @"# Guia rápido

* A interface consome recursos. Oculte a interface enquanto assiste a vídeos.

## Controles do controle

* [Trigger (Gatilho)]: seleção de arquivos, pressionar botões, arrastar controles deslizantes e busca (seek).
* [Grip (Pegada)] **+ movimento da mão:**
  * Apontando para o menu — **arrasta o painel da interface** no espaço.
  * Apontando para uma janela aberta (Help, visualizador de texto, teclado na tela) — **arrasta essa janela**.
  * Apontando para o vídeo — **gira a tela** ou orbita a esfera VR (para vídeos 180°/360°).
* [Analógico direito]:
  * *Cima/Baixo:* ajuste do volume (quando o raio não está sobre as listas) ou passagem de páginas nas pastas.
  * *Esquerda/Direita:* avanço ou retorno do vídeo (ou rotação confortável da esfera VR em 30°).
* [Botão A (direito) / X (esquerdo)]: Reproduzir / Pausar.
* [Botão B (direito) / Y (esquerdo)]:
  * *Toque curto:* ocultar / mostrar a interface.
  * *Segurar (3 s):* abrir o menu de saída.
* O raio permanece no controle cujo botão foi pressionado por último (gatilho, grip, A/X, B/Y ou clique do analógico).
* [Clique no analógico (Axis Click)]: centralizar a visão VR ou redefinir a posição da tela.

## Gerenciador de arquivos

* **Navegação:** as pastas aparecem à esquerda, os vídeos e imagens à direita. Use as setas inferiores ou o analógico para virar a página.
* **Menu de contexto:** faça um **toque longo (long press)** em um arquivo ou em um espaço vazio da lista para abrir o menu: [Copy], [Cut], [Paste], [Rename], [Delete].
* **Teclado virtual:** aparece quando é necessário digitar texto (por exemplo, para conexões SMB/NFS/servidores de mídia ou renomear). Se cobrir os campos, pode ser **agarrado com Grip e arrastado**; a posição é mantida até fechar o aplicativo.
* **Fontes:** armazenamento local, **pendrives USB**, **SMB** (pastas compartilhadas do Windows; [Discover] — procurar, [Connect] — conectar), **NFS** (exportações NFSv3 de Linux/NAS), **UPnP** (servidores de mídia domésticos), **WebDAV**, **URL de vídeo** direta (http/https) e **servidores de mídia Plex / Jellyfin / Emby**.
* **Carregamento longo:** ao abrir uma pasta, preparar o stream, verificar MVC/ISO e preparar o primeiro quadro é exibida a janela **[Processing...]**; ela fecha quando a reprodução está pronta ou em caso de erro.

## WebDAV

* Conexão: [Directory] → [WebDAV]. Endereço: [webdav://host/path] ou [webdavs://host/path] (HTTPS). Exemplo do Yandex Disk: [webdav://webdav.yandex.ru]. O endereço também pode apontar para um arquivo: [webdav://host/path/movie.mp4] abre o arquivo diretamente.
* [User]/[Password]: usuário e senha (autenticação Basic). Para o Yandex Disk e o Nextcloud você pode ativar o [Bearer token] e inserir um token OAuth ou uma senha de aplicativo.
* [Trust self-signed HTTPS]: permite um certificado não verificado nesta conexão. Necessário apenas para HTTPS com certificado autoassinado ou local; para http:// comum deixe desativado.
* [Connect]: abre a pasta do servidor; a navegação funciona como no gerenciador de arquivos normal. [Up] na raiz do servidor volta ao armazenamento local.
* O vídeo e o áudio são transmitidos em streaming diretamente (com seek); as imagens são colocadas em buffer numa pasta temporária com barra de progresso.
* Os últimos 4 servidores ficam guardados na lista [Recent]; [X] remove uma entrada, [Clear] limpa os campos digitados (a lista [Recent] não é alterada). As senhas ficam apenas no armazenamento privado do aplicativo e nunca são exibidas nem gravadas em logs.
* As operações com arquivos ([Copy], [Cut], [Paste], [Rename], [Delete]) funcionam no WebDAV e entre o WebDAV e o armazenamento local.
* Arquivos de texto (.txt, .md) do WebDAV abrem no editor de texto: são baixados para a pasta temporária privada do app (limite de 1 MB), podem ser editados e salvos de volta no servidor com [Save].

## SSH / SFTP

* Conexão: [Directory] → [SSH / SFTP]. O perfil guarda nome, host, porta, usuário, SO (Windows 10/11 ou Linux), autenticação (senha ou chave privada) e seus botões de comando.
* Senhas, chaves privadas, frases secretas e histórico de comandos são cifrados por uma chave do Android Keystore (AES-256-GCM) e nunca vão para PlayerPrefs, JSON de perfis ou logs. Se a chave do Keystore for perdida, os segredos não podem ser recuperados: digite-os de novo.
* Chave privada: [Private key] → escolher arquivo (OpenSSH ou PEM, limite 256 KB; pressione [Allow files] se a pasta não for legível). A frase secreta também fica no Keystore.
* A primeira conexão mostra a impressão digital SHA-256 da chave do servidor: [Trust & connect] a salva. Se a impressão mudar, a conexão fica bloqueada até pressionar [Replace key & connect]. [Forget host key] no perfil limpa a confiança.
* [Files] abre a pasta pessoal no navegador comum (sftp://perfil/caminho): vídeo e áudio em streaming com seek, imagens e texto (txt, md) baixados para uma pasta temporária. [Copy], [Cut], [Paste], [Rename], [Delete] e salvar capturas em uma pasta SFTP funcionam.
* [Console] abre o console SSH: shell PTY com saída linha a linha (^C interrompe, Tab completa, Esc cancela). Aplicativos em tela cheia (vim, htop, top) não são suportados. [Command...] envia uma linha, [History] guarda os últimos 50 comandos (cifrados), [Reconnect] reabre o shell, [Files] vai ao navegador.
* [Buttons] são botões de comando por perfil: rótulo, comando e confirmação antes de executar. Um novo perfil Windows já vem com [Shutdown PC] (shutdown /s /t 0); os modelos adicionam reiniciar, cancelar desligamento e bloquear. No console são executados via exec na mesma sessão SSH; para comandos de desligamento, a conexão cair após o envio conta como sucesso. No Linux, desligar exige sudo.
* O tempo limite de conexão é de 4 segundos, então a interface não trava com o PC desligado. Comandos do Windows usam cmd ou powershell (ajuste no perfil).

## NFS

* Conexão: [Directory] → [NFS network]. Endereço: [nfs://host/export/path] ou [host:/export/path], por exemplo [nfs://192.168.1.10/mnt/media].
* Um endereço sem caminho [nfs://host] com [Connect] lista as exportações do servidor (MOUNT v3); escolha uma pasta. [Up] sobe pelas pastas até a lista de exportações e depois para o armazenamento local.
* [Discover] procura servidores NFS na rede local via mDNS (_nfs._tcp), se o servidor anunciar o serviço.
* [UID] e [GID] são identificadores AUTH_SYS, padrão 0 (root/anonymous). Se a exportação usa root_squash ou restringe o acesso, informe o uid/gid do usuário do servidor. NFSv3 não usa login nem senha.
* Vídeo e áudio são transmitidos com seek pelo proxy local; imagens e texto são baixados para o cache com progresso.
* [Copy], [Cut], [Paste], [Rename] e [Delete] funcionam no NFS e entre NFS e armazenamento local. Os últimos 4 endereços ficam em [Recent]; [Clear] redefine UID/GID.
* O servidor deve ter NFSv3 sobre TCP, rpcbind/portmapper (porta 111) e mountd ativados.

## Servidores de mídia (Plex / Jellyfin / Emby)

* [Directory] → [Media servers]. Informe o endereço ([http://host:8096] para Jellyfin/Emby, [http://host:32400] para Plex) ou pressione [Discover LAN].
* Plex: [Plex PIN] mostra um código de 4 dígitos para https://plex.tv/link. Também é possível digitar login e senha da conta Plex e pressionar [Sign in]; se a conta usa verificação em duas etapas, use o Plex PIN.
* Jellyfin: [Quick Connect] cria um código para aprovar na interface web do servidor (Quick Connect), ou entre com [User] + [Password] e [Sign in].
* Emby: entre com [User] + [Password] e [Sign in]. Quick Connect é um recurso do Jellyfin; o Emby não suporta.
* [Trust self-signed HTTPS] é necessário apenas para endereços HTTPS com certificado autoassinado ou local (por exemplo [https://192.168.1.10:8920] ou um reverse proxy). Para http:// comum deixe desativado.
* Servidores salvos abrem como pastas: bibliotecas, Continue watching, [Search] e pôsteres carregados sob demanda. [X] remove um servidor.
* O vídeo é reproduzido diretamente (Direct Play, sem transcodificação). Legendas externas .srt/.ass/.vtt são carregadas automaticamente. A posição é sincronizada com o servidor e localmente por nome do arquivo + tamanho.
* ISO 3D Blu-ray e MVC MKV são reproduzidos se o servidor fornecer o arquivo (Emby, SMB, NFS, WebDAV, local). O Jellyfin não indexa arquivos .iso na biblioteca: isso é uma limitação do Jellyfin, não do player.

## URL de vídeo

* [Directory] → [URL-video]: link direto para um arquivo de mídia (http:// ou https://), por exemplo uma webcam, um NAS ou uma rádio na internet.
* [Play]: o player verifica o link (requisição HEAD) e inicia a reprodução imediatamente. O tipo de arquivo é detectado pela extensão ou pelo tipo de resposta: vídeo, áudio ou imagem.
* Autenticação: coloque [user:pass@] na URL ou preencha [User]/[Password] (Basic auth). Nesse caso o fluxo passa por um proxy local com suporte a seek.
* [Trust self-signed HTTPS]: permite um certificado não verificado (necessário apenas para HTTPS com certificado autoassinado).
* http:// não lista pastas: uma URL é um único arquivo. [Up] volta ao armazenamento local. Os últimos 4 links ficam memorizados.

## Configurações principais (coluna direita)

* [Ambient]: iluminação de fundo que reage às cores do vídeo.
* [Wrap (Projection)]: escolha da projeção da iluminação de fundo ([Flat], [180°], [360°], [Fisheye]).
* [3D]: ativa o conversor neural de 2D para 3D em vídeos comuns. Tem dois modos — [Neural] e [Motion]; o [Motion] exige menos do sistema, mas só funciona quando há movimento na cena. O estéreo nativo (Flat SBS/OU pelo nome do arquivo, MVC MKV ou ISO 3D Blu-ray) é detectado automaticamente e não precisa do conversor; o MVC é decodificado por software e exige folga de CPU.
* [Edge Fade / Curve]: suavização das bordas e curvatura da tela para conforto. O Curve se aplica a todas as telas planas: 2D, 2D→3D, Flat SBS/OU e MVC/3D Blu-ray; a VR esférica 180°/360° não é curvada.
* [Tracks]: seleção de faixas de áudio e legendas.
* [Encrypt (Vault)]: janela de criptografia de arquivos com PIN de 4 dígitos.

## Painéis laterais (asas)

Pressione [Preferences/VR], [Audio] ou [Visuals] para abrir as configurações avançadas:

### Mods / Preferences (painel esquerdo)

* [Crop]: corte automático ou manual das barras pretas. Para detectá-las é preciso um quadro claro, para que as barras não se misturem com o fundo preto da imagem. Se necessário, pressione de novo [Crop] ou [Auto re-scan]. O corte automático pode causar engasgos na imagem.
* [VR Video]: seleção do formato de vídeo VR ([Mono]/[SBS]/[OU] para [180°] e [360°]).
* [Speed]: acelera ou desacelera o vídeo de 0.25x a 4x.
* [Refresh Rate]: muda a tela para [100 Hz] ou [120 Hz] (se suportado). [120 Hz] pode deixar a reprodução mais fluida, mas junto com o modo 3D Neural podem ocorrer microtravamentos e maior carga no headset. [120 Hz] também pode provocar cintilação, especialmente em áreas claras.
* [Transparency]: transparência do fundo. [Alpha-packed] desempacota a máscara SBS-fisheye empacotada de seis segmentos nos cantos e faixas centrais (normalmente vermelho sobre preto), em vez de fazer uma chave de cor. Recorta o fundo e compõe os objetos sobre o passthrough das câmeras do headset. Arquivos com sufixo [_alpha] são detectados automaticamente. [Channel] escolhe Red/Green/Blue/Luma, [Invert matte] inverte o fundo, [Matte level] e [Edge softness] ajustam o recorte. [Source alpha] e a chave de cor continuam disponíveis.
* [Passthrough]: fundo real das câmeras do headset (Realidade Mista). Ativado automaticamente junto com a transparência.

### Audio (painel direito)

* [Spatial Audio]: som espacial (vinculado à tela).
* [EQ & Reverb]: equalizador de 3 bandas, ajuste de reverberação e limitador de proteção contra sobrecargas.
* [Master Volume]: controle deslizante vertical de volume.

### 2D-3D Tweaks / Depth (painel direito)

* Ajuste fino do 3D neural: força da profundidade, separação dos olhos (IPD), suavização, amortecimento de movimento.
* [Presets]: salva até 3 perfis de configurações.
* [Eye height]: calibração manual da altura dos olhos.
* [IPD]: distância interpupilar 32–80 mm (64 mm é neutro). Afeta todos os formatos estéreo: 2D→3D (escala de paralaxe), VR 180°/360°, Flat SBS/OU e MVC/3D Blu-ray (deslocamento de amostragem por olho).

### Visuals & Filters (painéis esquerdo e direito)

* **Correção básica:** [Sharpening], [Saturation], [Contrast], [Gamma].
* [Kaleidoscope]: ""dobra"" o quadro do vídeo formando padrões de calidoscópio.
* [Color]: isolamento de cor, [Tritone], rotação ou espelhamento do quadro.
* [Hands]: aparência nos controles: [Off] / [Mittens] (luvas opacas) / [Claws] (pinças). O botão alterna os modos. As luvas apertam com o gatilho e o grip; as pinças fecham com o gatilho e tensionam com o grip. As mãos são desenhadas sobre qualquer vídeo (incluindo 2D→3D e VR 180°/360°), mesmo com o painel oculto; não é usado rastreamento de mãos.
* [Filters (Night)]: modos [Neon], [IR], [HDR]. Ajuste da ""lanterna"", da vinheta e do tom global ([Hue]).

## Legendas

Abra [Tracks] na coluna direita (ou [Audio] → [Tracks]): faixas, atraso, tamanho e cor, arquivos externos e o bloco AUTO SUBTITLES.

* Em SUBTITLES escolha [Off] ou uma faixa: embutida, sidecar ao lado do vídeo ou externa/do servidor.
* [Load external subtitle  (.srt .vtt .ass .ssa .idx)] abre o navegador: .srt, .vtt, .ass, .ssa e VobSub (.idx com .sub). Imagens VobSub são exibidas como PGS.
* Em streams de rede (SMB, NFS, WebDAV, HTTP/TorrServe, servidores de mídia) a extração de faixas de texto embutidas fica desativada para não travar o vídeo: use um .srt externo ou legendas automáticas. Live PGS funciona em MVC 3D ISO.
* [Subtitle delay]: desloca as legendas com [-0.5], [-0.1], [+0.1], [+0.5] e [Reset]. [Subtitle scale] ajusta o tamanho; os botões de cor escolhem a cor do texto.
* [Search: Auto]: idioma de reconhecimento para as legendas. Alterna entre Auto (detectado pelo áudio com o pacote en-ru-uk) ou um idioma dos pacotes TinyASR instalados. Configuração separada do idioma do teclado e do microfone.
* [Generate subtitles]: cria uma faixa Auto (idioma) a partir da fala do vídeo. Funciona com arquivos locais e streams de rede (SMB, NFS, WebDAV, UPnP/servidores de mídia, HTTP/TorrServe); as frases aparecem durante o processamento. Enquanto roda, o botão vira [Cancel generating...].
* [Translate to: ...]: Original only, Русский, English, Español, Français, Italiano, Português, 日本語. [Translate] / [Translate active track] traduz as legendas automáticas ou a faixa de texto selecionada; o idioma de origem é detectado automaticamente e a tradução aparece de forma progressiva.
* Só ru, en, es, fr, it, pt e ja podem ser traduzidos (pares sem inglês passam pelo inglês). [Install translation model from device] instala uma pasta de modelo do dispositivo; en→ru já vem integrado. Para outros pares o download é oferecido no primeiro uso.
* Legendas em imagem PGS/VobSub não podem ser traduzidas. Músicas e canções são reconhecidas pior; escolha o idioma manualmente em [Search] em vez de Auto.

## Vault (criptografia)

Você pode criptografar seus vídeos com um código de 4 dígitos.

* [Modo Live]: permite assistir aos vídeos criptografados ""em tempo real"" direto do disco, sem criar cópias temporárias (início instantâneo).
* [Permanently]: descriptografia completa do arquivo com exclusão do original.
* Para criptografar o vídeo atual, pressione o botão Encrypt, digite um código de 4 dígitos, pressione criptografar e depois repita o código ([Clear] limpa a digitação). A criptografia pode ser rápida ([Fast] — só cabeçalhos) ou completa ([Full Encryption]). A completa leva tempo e exige espaço extra no aparelho para a descriptografia ""Live"". Para apenas esconder os arquivos de olhares casuais, o [Fast] é recomendado (selecionado por padrão).

## Recursos úteis

* [Resume]: se você interrompeu um filme longo (mais de 10 minutos), o player oferece continuar de onde parou. A posição é salva por nome do arquivo + tamanho, então o mesmo arquivo continua de qualquer fonte (local, USB, SMB, NFS, WebDAV, URL ou servidor de mídia); no Plex/Jellyfin/Emby a posição do servidor tem prioridade.
* [Auto-Play]: passagem automática para o próximo vídeo da pasta.
* [Follow Head]: a interface vai sempre ficar ""flutuando"" na frente do seu olhar.
* [Eco Mode]: desliga efeitos de renderização desnecessários para poupar bateria e reduzir o aquecimento.
* [FPS]: mostra os FPS atuais e a quantidade de quadros descartados (STALE) no formato FPS/STALE. O ideal é FPS 60 ou mais / STALE próximo de ""0"".";
    }
}
