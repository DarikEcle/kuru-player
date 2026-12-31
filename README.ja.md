# Kürü

**Quest 3 / 3S 向けのオープンソース VR メディアプレーヤー。**

[English](README.md) · [Русский](README.ru.md) · [Español](README.es.md) · [Français](README.fr.md) · [Italiano](README.it.md) · [Português](README.pt.md)

**Kürü** は Quest 3 / 3S 向けのスタンドアロン VR メディアプレーヤーです。通常の 2D 映像、180°/360° 映像を再生し、2D 映画をヘッドセット上でリアルタイムにステレオ 3D へ変換します。空間オーディオ、アンビエントライト、ローカルストレージ・LAN 共有・メディアサーバー向けのファイルマネージャーも備えています。ARM64 および Android 12 以上が必要です。

広告・アカウント・テレメトリーはありません。Kürü は **GPL-3.0** のオープンソースです。[Releases](https://github.com/DarikEcle/kuru-player/releases) から最新の APK をダウンロードできます。

**ベータ版。** プロジェクトは利用可能な状態ですが、一部の機能はまだ追加のテストが必要なため、現在は **ベータ版** です。バグやプレーヤーの改善提案がありましたら、[Issues](https://github.com/DarikEcle/kuru-player/issues) でお知らせください。

## 主な機能

- **VR・3D 映像** — ネイティブ 180°/360° SBS/OU、MV-HEVC、HEVC アルファレイヤー、H.264 MVC（3D Blu-ray ISO/SSIF/MKV）、フラット SBS/OU。ハードウェアデコードとソフトウェアフォールバック（AV1/dav1d、VC-1）。
- **リアルタイム 2D→3D** — ZipDepth によるオンデバイス深度推定（Neural、Motion、Hybrid、および GPU フォールバック付きの実験的 Neural NPU モード）、深度カットアウト、眼幅・眼高調整、曲面スクリーン、エッジフェード、自動クロップ、動き補正。
- **オーディオ** — AC-3、E-AC-3、TrueHD、DTS のデコード、映像に合わせた空間オーディオ、EQ、リバーブ、リミッター、アンビソニック対応。
- **ミュージックビジュアライザー** — 正方形・円・180° 球の形で表示できる 8 つの無限プロシージャルシーン（Sound Wave を含む）。キックで明るさ、音楽入力が強いほどコントラストが下がる反転コントラスト。
- **字幕** — 埋め込み・外部 SRT/VTT/ASS/SSA、PGS/VobSub、オンデバイス自動字幕、ライブ字幕、オフライン翻訳。
- **ソースとファイルマネージャー** — ローカルストレージと USB、SMB 2/3、NFS、内蔵 SSH コンソールとカスタム端末制御ボタン（電源のオン/オフや再起動など）を備えた SFTP/SSH、WebDAV、UPnP/DLNA ブラウザーとレンダラー、メディアサーバー、直接 URL。コピー・移動・名前変更・削除・サムネイル・ページ送りに対応。
- **その他** — 暗号化ボルト、テキストビューアー/エディター、音声入力付きオンスクリーンキーボード、アンビエントパススルー。

## ソースからのビルド

Unity プロジェクトは [`app/`](app) にあります。Unity 6000.6.6f1（Android、ARM64、IL2CPP、URP）と OpenXR でビルドし、バッチのエントリーポイントは `KuruPlayer.EditorTools.BuildApk.Build` です。ネイティブコンポーネントは `app/native` と `tools/`、Java プラグインは `app/Assets/Plugins/Android/` にあります。ビルド手順は [`BUILDING.md`](BUILDING.md)、サードパーティ依存の一覧は [`docs/`](docs) を参照してください。

## ライセンスと通知

Kürü は **GNU GPL v3.0** で配布されます（[`LICENSE`](LICENSE) を参照）。APK には GPL-3.0 のコンポーネント（Jellyfin Media3 FFmpeg decoder、NextLib media3ext、FFmpeg HEVC ビルド、TinyASR）が含まれるため、配布されるアプリケーションは GPL-3.0 の結合著作物となります。著作権表示、ライセンス全文、ソースへのリンクは [`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md) にあります。

Quest、Unity、Android、Dolby、DTS、Blu-ray Disc、DLNA、Plex、Jellyfin、Emby などの名称は各所有者の商標です。Kürü はこれらの企業と提携しておらず、承認も受けていません。映像・音声コーデックの技術は特許の対象となる場合があります。GPL-3.0 ライセンスは Kürü のコードを使用・研究・変更・再配布する権利を与えますが、コーデック技術に関する特許権は付与せず、法的助言の代わりにもなりません。
