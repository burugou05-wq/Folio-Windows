# Google Drive 同期設定ガイド（Windows 版）

Folio for Windows は、macOS 版・Android 版と共通の [Google Drive 同期仕様書（Spec Version 1）](https://github.com/burugou05-wq/Folio/blob/main/docs/google-drive-sync-spec.md) に準拠しています。

## 1. セキュリティおよびリポジトリ運用ポリシー

**OAuth Client ID / Client Secret などの認証情報は Git リポジトリにコミットしないでください。**

Folio for Windows は以下の優先順で OAuth 設定を読み込みます。

1. 環境変数 `FOLIO_GOOGLE_CLIENT_ID` / `FOLIO_GOOGLE_CLIENT_SECRET`
2. ユーザーがアプリ内の「Google Drive 同期設定」画面から入力し保存した設定（`%LOCALAPPDATA%\Folio\sync-config.json`）
3. ビルド済みアプリ実行ディレクトリに配置された任意の `oauth-defaults.json`（GitHub Actions のシークレット注入等で生成、`.gitignore` 対象）

取得したアクセストークン・リフレッシュトークンは **Windows DPAPI (`ProtectedData`, `CurrentUser`)** で暗号化して `%LOCALAPPDATA%\Folio\auth-tokens.dat` に保存され、ログへ出力されることはありません。

## 2. Google Cloud プロジェクトでの設定手順（管理者向け）

macOS 版・Android 版と同一のライブラリ（`マイドライブ/Folio/`）を `drive.file` スコープのまま共有するには、**同一の Google Cloud プロジェクト** 配下で Windows 用（またはデスクトップ用）OAuth クライアントを作成してください。

1. Google Cloud Console で macOS / Android 版と同一のプロジェクトを開く。
2. 「API とサービス」→「認証情報」→「認証情報を作成」→「OAuth クライアント ID」を選択。
3. アプリケーションの種類として **「デスクトップ アプリ」** を選択（PKCE + ループバックリダイレクト `http://127.0.0.1:<port>/callback` を自動利用します）。
4. スコープは以下が利用されます（OAuth 同意画面で許可されていることを確認してください）：
   - `https://www.googleapis.com/auth/drive.file`
   - `https://www.googleapis.com/auth/userinfo.email`
   - `https://www.googleapis.com/auth/userinfo.profile`
5. 発行された Client ID（およびデスクトップクライアントの Client Secret）を、以下のいずれかで適用します：
   - **個人利用 / 開発時**: アプリ内の「Google Drive 同期」→「高度な設定」に入力、または環境変数 `FOLIO_GOOGLE_CLIENT_ID` / `FOLIO_GOOGLE_CLIENT_SECRET` を設定。
   - **GitHub Actions 配布ビルド時**: リポジトリの Secrets に `FOLIO_GOOGLE_CLIENT_ID` と `FOLIO_GOOGLE_CLIENT_SECRET` を登録すると、リリースワークフローがビルド成果物にのみ `oauth-defaults.json` を同梱します（ソースリポジトリには残りません）。
