# Folio for Windows

[![Folio (macOS)](https://img.shields.io/badge/macOS-Folio-24292F?style=for-the-badge&logo=apple&logoColor=white)](https://github.com/burugou05-wq/Folio)
[![Folio-Android](https://img.shields.io/badge/Android-Folio--Android-3DDC84?style=for-the-badge&logo=android&logoColor=white)](https://github.com/burugou05-wq/Folio-Android)

Windows 11 向けのネイティブイラスト管理・鑑賞アプリです。C# / .NET 10 / WinUI 3（Windows App SDK 2.7）で実装しており、Mica 背景や Fluent Design を取り入れた静かで洗練された操作感を目指しています。

macOS 版（[burugou05-wq/Folio](https://github.com/burugou05-wq/Folio)）および Android 版（[burugou05-wq/Folio-Android](https://github.com/burugou05-wq/Folio-Android)）と Google Drive 双方向同期仕様（Spec Version 1）で完全互換です。

| ライブラリ一覧（ライト） | 作品ビューア（2ペイン・ダーク） |
| :---: | :---: |
| ![ライブラリ一覧](docs/screenshots/library-windows.png) | ![作品ビューア](docs/screenshots/viewer-windows-dark.png) |

## 主な機能

- **作品単位での管理・複数ページ・イラスト / 漫画種別対応**: 差分や連作・漫画形式を 1 作品にまとめて管理できます。作品ごとに「イラスト / 漫画」を設定でき、サブヘッダーから「すべて / イラスト / 漫画」を切り替えられます（Google Drive 経由で macOS / Android と互換タグ同期）。ページ追加、並べ替え、表紙変更、ページ削除に対応。
- **元画質のまま保存・自然順ソート**: ファイル選択、フォルダ取り込み、エクスプローラーからのドラッグ＆ドロップに対応し、無断圧縮を行わず元画像の画質をそのまま保持します。フォルダ取り込みや一覧は自然順ソート（`page2` → `page10`）に対応。
- **X / pixiv リンクからの作品取得（R-18対応）**: `x.com` / `twitter.com` の投稿リンク（`pbs.twimg.com`）に加え、`pixiv.net/artworks/...`・`i.pximg.net` からオリジナル画質でダウンロードして登録できます。アプリ内の pixiv ログイン（WebView2 + `PHPSESSID` フォールバック、DPAPI 暗号化保存）を使えば R-18・ログイン限定作品も取得可能です。複数枚投稿・漫画自動判定・キャンセル・エラー時クリーンアップに対応。
- **充実したメタデータ管理**: タイトル、作者、種別（イラスト / 漫画）、区分（オリジナル / 二次創作）、元作品、キャラクター・タグ（トークンエディター＋既存候補＋クリック絞り込み）、複数出典リンク、メモ、お気に入りを管理できます。
- **快適な作品ビューア**: 一覧と詳細の切り替え、2ペイン表示、`F11` / `Esc` による全画面表示、連続縦スクロール / 1ページ表示（レイアウト・右ペイン状態自動保存）、ズーム（ダブルクリック / ピンチ / `Ctrl+ホイール` / `Ctrl++` / `Ctrl+-` / `Ctrl+0` / ウィンドウフィット）、拡大時ドラッグ移動、タッチパッド横スワイプに対応。
- **完全ローカルの統合検索（文字 + オンデバイス AI）**: 1つの検索バーに入力するだけで、メタデータの文字列一致検索（AND）と ONNX Runtime（DirectML GPU 推論 ＋ CPU フォールバック）による日本語・英語自然言語検索、色調・明るさ・彩度解析を自動統合してオフラインで検索します。似たイラスト検索にも対応し、画像は外部へ送信しません。
- **アプリ内ヘルプ・ガイド**: `F1` / `Ctrl+?` やサイドバーの `?` ボタンから機能ガイドやショートカット一覧を確認できます。
- **Google Drive 双方向同期**: PKCE + ループバックリダイレクトによる OAuth 2.0 認証と 3-way 同期（Tombstone・Last-Write-Wins・削除後編集復元）に対応。トークンは Windows DPAPI で暗号化保存します。
- **自動アップデート**: GitHub Releases を確認し、アーキテクチャ別（x64 / ARM64）Windows パッケージの SHA-256 検証付き更新に対応しています。

## 動作環境

- Windows 11（x64 / ARM64）— Windows 10 19041 以降でも動作（Mica は Windows 11 で有効）
- 自己完結型ビルドのため、ランタイムの事前インストールは不要です

## インストール方法

> **署名に関するご注意**: 現在の個人開発・配布パッケージは**未署名（Unsigned）**です。初回起動時に Windows SmartScreen の保護警告が表示された場合は、発行元を確認のうえ「詳細情報」→「実行」を選択してください。未署名の `.msix` パッケージはそのままではインストールできません（ZIP またはセットアップインストーラをご利用ください）。

1. Releases から `Folio-vX.Y.Z-win-x64.zip`（または `win-arm64.zip`）をダウンロードします。
2. 必要に応じて `SHA256SUMS.txt` でハッシュ値を検証します：
   ```powershell
   Get-FileHash .\Folio-v1.1.0-win-x64.zip -Algorithm SHA256
   ```
3. 任意のフォルダに展開し、`Folio.Windows.exe` を起動します。

## ビルド・テスト・パッケージ生成手順

### 前提条件
- .NET 10 SDK (`10.0.x`)
- Windows 10/11 環境

### ビルド＆テスト
```powershell
pwsh -File scripts/build.ps1 -Platform x64 -Configuration Release -RunTests
```

### 配布パッケージ生成（x64 / ARM64）
```powershell
powershell -ExecutionPolicy Bypass -File scripts/package.ps1 -Version "1.1.0"
```
`dist/` ディレクトリに `Folio-v1.1.0-win-x64.zip`、`Folio-v1.1.0-win-arm64.zip`、および `SHA256SUMS.txt` が生成されます（Inno Setup 導入環境では `*-setup.exe` も生成されます）。

## ドキュメント

- [macOS版・Windows版 機能互換性チェックリスト](docs/feature-parity.md)
- [オンデバイス AI 検索モデル・ライセンス情報](docs/ai-model-licensing.md)
- [Google Drive 同期設定ガイド](docs/google-drive-setup.md)
