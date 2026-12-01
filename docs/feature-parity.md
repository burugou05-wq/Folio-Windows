# macOS版とWindows版の機能互換性チェックリスト（Feature Parity）

参照元:
- macOS版: `burugou05-wq/Folio` (`main`)
- Android版: `burugou05-wq/Folio-Android`
- Windows版: `Folio-Windows` (`v1.1.0`)

## 1. ライブラリ管理・ナビゲーション

| 機能 | macOS版 参照実装 | Windows版 実装 | 検証結果 | 備考・未対応事項 |
| --- | --- | --- | --- | --- |
| すべての作品 / お気に入り / 複数ページ作品 | `SidebarView.swift`, `LibraryStore.swift` | `SidebarView.xaml.cs`, `LibraryStore.cs` | 実装・UI確認済 | 件数表示・選択ハイライト対応 |
| オリジナル / 二次創作の分類 | `SidebarView.swift`, `ArtworkModels.swift` | `SidebarView.xaml.cs`, `ArtworkModels.cs` | 実装・単体テスト済 | - |
| イラスト / 漫画 種別管理・絞り込み | `ArtworkModels.swift`, `MainContentView.swift` | `ArtworkModels.cs`, `GalleryGridView.xaml.cs` | 実装・単体テスト済 | 予約タグ（`イラスト`/`漫画`）互換、サブヘッダー切替、`UserVisibleTags` 分離 |
| 作者 / キャラクター / 元作品 / タグ別分類と件数 | `LibraryStore.swift` (`allArtists` 等) | `LibraryStore.cs` (`AllArtists` 等) | 実装・UI確認済 | 件数降順＋自然順ソート |
| サイドバー開閉状態の永続化 | `SidebarView.swift` (`@AppStorage`) | `UiSettingsService.cs` (`ui-settings.json`) | 実装・UI確認済 | セクション単位・ビューアレイアウト・インスペクタ状態も保存 |
| ナビゲーション履歴（戻る・進む） | `LibraryStore.swift` (`goBack`/`goForward`) | `LibraryStore.cs` (`GoBack`/`GoForward`) | 単体テスト済 | 削除済み作品の自動スキップ対応、`Alt+Left`/`Alt+Right` |
| 並び替え（新しい順 / 古い順 / タイトル順 / 作者順） | `MainContentView.swift`, `LibraryStore.swift` | `MainWindow.xaml.cs`, `LibraryStore.cs` | 実装・UI確認済 | 自然順ソート（`NaturalStringComparer` / `StrCmpLogicalW`）対応 |
| メタデータからの直接絞り込み | `ArtworkDetailView.swift` | `ArtworkDetailView.xaml.cs`, `ChipTokenEditor.xaml.cs` | 実装・UI確認済 | 作者・元作品・キャラ・タグをクリックで絞り込み |

## 2. 作品メタデータ・インポート

| 機能 | macOS版 参照実装 | Windows版 実装 | 検証結果 | 備考・未対応事項 |
| --- | --- | --- | --- | --- |
| 作品メタデータ全項目 | `ArtworkModels.swift` | `ArtworkModels.cs` | 実装・JSON互換テスト済 | UUID（大文字標準）、作成/更新日時（ISO 8601 UTC） |
| キャラ・タグのトークンエディター | `ChipTokenEditor.swift` | `ChipTokenEditor.xaml(.cs)` | 実装・UI確認済 | カンマ/Enter区切り入力、既存候補チップ、クリック絞り込み |
| ファイル・フォルダからの取り込み | `LibraryStore.swift` (`presentImportPanel`) | `MainWindow.xaml.cs` (`FileOpenPicker`/`FolderPicker`) | 実装済 | サブフォルダ再帰探索・自然順ソート |
| ドラッグ＆ドロップ（一覧・詳細ビュー） | `GalleryGridView.swift`, `ArtworkDetailView.swift` | `GalleryGridView.xaml.cs`, `ArtworkDetailView.xaml.cs` | 実装済 | エクスプローラーからのファイル/フォルダドロップ対応 |
| 1作品まとめ / 個別作品登録の切替 | `ImportArtworkSheet.swift` | `ImportArtworkDialog.xaml.cs` | 実装・統合テスト済 | - |
| ページ追加 / 並べ替え / 表紙設定 / ページ削除 | `LibraryStore.swift`, `ArtworkDetailView.swift` | `LibraryStore.cs`, `ArtworkDetailView.xaml.cs` | 単体テスト済 | 最低1ページ維持 |
| 元画像の無劣化保存・解像度・サイズ記録 | `LibraryStorage.swift` (`CGImageSource`) | `LibraryStorage.cs` (WIC `BitmapDecoder`) | SHA-256一致テスト済 | EXIF Orientation 5〜8 の縦横入替対応 |
| サムネイル非同期生成・キャッシュ | `ThumbnailCache.swift` (`NSCache`) | `ThumbnailCache.cs` + `AsyncArtworkImage.cs` | 実装・UI確認済 | 最大400件 / 96MB LRU、バックグラウンドWICデコード |

## 3. X（Twitter）・pixiv リンクからの作品取得

| 機能 | macOS版 参照実装 | Windows版 実装 | 検証結果 | 備考・未対応事項 |
| --- | --- | --- | --- | --- |
| 投稿URL / `pbs.twimg.com` / pixiv URL 解析 | `XMediaDownloader.swift` | `XMediaDownloader.cs` | 単体テスト済 | `x.com`, `twitter.com`, `fxtwitter`, `vxtwitter`, `pixiv.net`, `i.pximg.net` 対応 |
| `fxtwitter` / `vxtwitter` / pixiv API 経由の複数画像取得 | `XMediaDownloader.swift` | `XMediaDownloader.cs` | モックHTTP統合テスト済 | `name=orig` / pixiv `original` 優先、種別・区分・タグ・メモ自動推定 |
| pixiv アプリ内ログイン（R-18等対応） | `PixivAuthService.swift`, `PixivLoginSheet.swift` | `PixivAuthService.cs`, `PixivLoginDialog.xaml.cs` | 単体テスト済 | WebView2 + `PHPSESSID` 手動入力フォールバック、DPAPI 暗号化保存 |
| `@handle` 作者自動補完・出典リンク保持 | `XMediaDownloader.swift` | `XMediaDownloader.cs` | 単体テスト済 | X 非公開投稿等の認証回避は未実装（仕様通り尊重） |
| 進捗表示・キャンセル・エラー時一時ファイル削除 | `XLinkImportSheet.swift` | `XLinkImportDialog.xaml.cs`, `XMediaDownloader.cs` | 統合テスト済 | 即時追加スイッチ、インポート前プレビュー、ログイン再試行導線対応 |

## 4. 作品ビューア・UI・Windows最適化

| 機能 | macOS版 参照実装 | Windows版 実装 | 検証結果 | 備考・未対応事項 |
| --- | --- | --- | --- | --- |
| 作品一覧 / 2ペイン詳細 / 全画面表示 | `MainContentView.swift`, `ArtworkDetailView.swift` | `MainWindow.xaml.cs`, `ArtworkDetailView.xaml.cs` | 実装・UI確認済 | `F11` 全画面切替、`Esc` 解除、外部解除同期 |
| 連続縦スクロール / 1ページ表示 / 前後ページ移動 | `ArtworkDetailView.swift` | `ArtworkDetailView.xaml.cs` | 実装・UI確認済 | 左右矢印キー・スワイプページ送り、表示形式永続化、縦スクロール追従 |
| ズームイン / アウト / リセット / Fit / パン | `ArtworkDetailView.swift` | `ArtworkDetailView.xaml.cs` | 実装済 | 1ページ・縦スクロール両方でダブルタップ・ピンチ・ドラッグ移動・`Ctrl+ホイール`対応 |
| Fluent Design (Mica / Acrylic / ライト・ダーク) | SwiftUI Liquid Glass | WinUI 3 `MicaBackdrop` + `AcrylicBrush` | 実装・スクリーンショット確認済 | Windows 11 ネイティブタイトルバー統合 |
| ヘルプ・ショートカット画面・キーボード操作 | `HelpSheet.swift`, `FolioApp.swift` | `HelpDialog.xaml.cs`, `MainWindow.xaml.cs` | 実装済 | `F1`/`Ctrl+?`, `Ctrl+F`, `Ctrl+O`/`Ctrl+N`, `Ctrl+L`, `Ctrl+Shift+S`, `Alt+矢印` |

## 5. オンデバイス AI 検索

| 機能 | macOS版 参照実装 | Windows版 実装 | 検証結果 | 備考・未対応事項 |
| --- | --- | --- | --- | --- |
| 統合検索（文字検索 ＋ AI検索の自動併用） | `SemanticSearchEngine.swift` (`unifiedSearch`) | `SemanticSearchEngine.cs` (`UnifiedSearchAsync`) | 単体テスト済 | タイトル/作者/元作品/キャラ/タグ/リンク/メモ＋色調・CLIP意味検索を単一検索バーで統合 |
| 色合い・明るさ・彩度プロファイル（HSV 24x24） | `VisualIndexer.swift` | `ColorProfileExtractor.cs` | 単体テスト済 | macOSと同一の色相バケット・日本語タグ |
| ローカルAI画像/テキスト埋め込み検索（日英） | Apple Vision + NaturalLanguage | `OnnxVisualAnalyzer.cs` (`clip-japanese-base-v2-onnx`) | DirectML・CPU両環境テスト済 | DirectML GPU推論＋CPU自動フォールバック |
| 似たイラスト検索（視覚的類似） | `VNFeaturePrintObservation` | 256次元CLIP特徴コサイン類似度 | 統合テスト済 | Apple Vision特徴と非互換のため端末ごとにローカル再解析 |
| バックグラウンド解析・インデックス再構築 | `LibraryStore.swift` | `LibraryStore.cs` + `SqliteCacheStore.cs` | 実装・スケールテスト済 | SQLiteキャッシュ保存（Google Drive非同期対象） |

## 6. Google Drive 双方向同期（Spec v1）

| 機能 | macOS版 参照実装 | Windows版 実装 | 検証結果 | 備考・未対応事項 |
| --- | --- | --- | --- | --- |
| OAuth 2.0 + PKCE + ループバックリダイレクト | `GoogleAuthService.swift` (`NWListener`) | `GoogleAuthService.cs` (`TcpListener`) | 実装済 | Windows実アカウントでの対話ログインは外部認証設定のため未自動化（[ブロッカー/手順書](google-drive-setup.md)） |
| 資格情報の安全保存・ログ非出力 | `LibraryStorage.swift` | `LibraryStorage.cs` (Windows DPAPI `ProtectedData`) | 暗号化・復号テスト済 | トークン・個人情報はログ出力しない |
| サインアウト時のトークン失効・状態リセット | `GoogleAuthService.swift`, `LibraryStore.swift` | `GoogleAuthService.cs`, `LibraryStore.cs` | 単体テスト済 | `oauth2.googleapis.com/revoke` 送信＋`SyncState` 初期化 |
| `PortableArtwork` / `Tombstones` / `appProperties` | `ArtworkModels.swift`, `GoogleDriveClient.swift` | `SyncModels.cs`, `GoogleDriveClient.cs` | JSON互換テスト済 | `/`区切り、ISO8601 UTC、未知フィールド無視 |
| 3-way 同期・LWW（同値はリモート優先）・復元 | `LibrarySyncEngine.swift` | `LibrarySyncEngine.cs` | 統合テスト済 | 画像アップロード後に `artwork.json` 更新、削除後編集の復元 |
| 同期UI・独自OAuth設定・既定復元 | `GoogleSyncSheet.swift` | `GoogleSyncDialog.xaml.cs`, `SidebarView.xaml.cs` | 実装済 | 起動時同期、自動同期トグル、手動同期 |

## 7. 自動アップデート・配布

| 機能 | macOS版 参照実装 | Windows版 実装 | 検証結果 | 備考・未対応事項 |
| --- | --- | --- | --- | --- |
| GitHub Releases 更新確認・リリースノート表示 | `AppUpdater.swift`, `UpdateSheet.swift` | `AppUpdater.cs`, `UpdateDialog.xaml.cs` | 単体テスト済 | `burugou05-wq/Folio-Windows` 参照、`.dmg` 除外 |
| アーキテクチャ別パッケージ選択・SHA-256検証 | `AppUpdater.swift` | `AppUpdater.cs` | 単体テスト済 | `win-x64` / `win-arm64` 判定、`SHA256SUMS.txt` 照合 |
| ユーザーデータを保持した更新適用 | `AppUpdater.swift` (`.dmg`置換) | `MainViewModel.cs` (ZIP置換/インストーラ起動) | 構成実装済 | 公開リリース未作成のため実ダウンロード更新はリリース公開後に検証 |
| インストーラ / パッケージ生成 | `scripts/build_dmg.sh` | `scripts/package.ps1`, `installer.iss`, `package_msix.ps1` | x64/ARM64生成済 | 未署名ビルド（証明書未導入環境のため `iscc` による `.exe` はCIで生成） |
