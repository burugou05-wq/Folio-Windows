using Folio.Windows.Helpers;
using Folio.Windows.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.System;

namespace Folio.Windows.Views.Dialogs;

public enum HelpActionRequest
{
    None,
    OpenSyncSettings,
    CheckUpdates
}

public sealed partial class HelpDialog : ContentDialog
{
    private readonly MainViewModel _vm;

    public HelpActionRequest RequestedAction { get; private set; } = HelpActionRequest.None;

    public HelpDialog(MainViewModel vm)
    {
        InitializeComponent();
        _vm = vm;
        CategoryList.SelectedIndex = 0;
    }

    private void CategoryList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CategoryList.SelectedItem is not ListViewItem item || item.Tag is not string tag) return;
        RenderCategory(tag);
    }

    private void RenderCategory(string tag)
    {
        ContentPanel.Children.Clear();

        switch (tag)
        {
            case "importing":
                AddSectionTitle("作品の追加・インポート");
                AddCard("\uE91B", "ファイル・フォルダからの取り込み",
                    "ツールバーの「+」ボタン（Ctrl+O / Ctrl+N）、オプションメニューの「フォルダから作品を取り込む...」、または一覧画面へのドラッグ＆ドロップで画像やフォルダを追加できます（自然順ソート対応）。複数枚を「1つの作品としてまとめる」か「1枚ずつ個別登録」するか選べます。作品を開いた状態で画像をドロップするとページを追加できます。");
                AddCard("\uE71B", "X（Twitter）・pixiv リンクからの画像取得（Ctrl+L）",
                    "X の投稿 URL（x.com / twitter.com）、画像直リンク（pbs.twimg.com）、pixiv の作品 URL（pixiv.net/artworks/...）、i.pximg.net の URL を貼るだけで、オリジナル画質で取得できます。複数枚投稿や漫画作品も自動で 1 作品にまとまり、タイトル・作者・種別・タグ・出典リンクが自動入力されます。");
                AddCard("\uE77B", "pixiv ログインと年齢制限（R-18）作品",
                    "X / pixiv リンク追加ダイアログの「pixiv にログイン」からサインインすると、アカウント設定で許可されている R-18・ログイン限定作品も取得できます。セッションは Windows DPAPI で暗号化してローカルにのみ保存され、Google Drive には同期されません。");
                break;

            case "viewer":
                AddSectionTitle("作品ビューアと情報編集");
                AddCard("\uE8B9", "1ページ表示と連続縦スクロール表示",
                    "画面下部のフローティング HUD から「1ページ表示」と「連続縦スクロール表示」をいつでも切り替えられます（選択した表示形式と右ペインの開閉状態は自動保存されます）。");
                AddCard("\uE8A3", "ページ送り・ズーム・移動操作",
                    "・1ページ表示のページ送り: 精密タッチパッド2本指横スワイプ、左右矢印キー（← / →）、画面左右端ボタン、下部ページドット\n・ズーム切替: ダブルクリック（100% ↔ 200%）、ピンチ操作、Ctrl+ホイール、Ctrl++ / Ctrl+- / Ctrl+0（縦スクロール・1ページ両対応）\n・拡大中の移動: 左ドラッグまたはスクロールで自由に位置を動かせます");
                AddCard("\uE90D", "2ペイン編集・ページ並べ替え・全画面",
                    "右側の情報ペインでタイトル・作者・種別（イラスト / 漫画）・区分（オリジナル / 二次創作）・元作品・キャラクター・タグ・出典リンク・メモを編集できます。作者・元作品・キャラ・タグは入力中に全ライブラリから動的絞り込みでき、クリックでその条件に絞り込めます。F11 / 全画面ボタン（Esc で解除）で没入表示も可能です。");
                break;

            case "search":
                AddSectionTitle("統合検索（文字 + オンデバイス AI）と種別フィルタ");
                AddCard("\uE721", "文字検索と AI 検索の完全統合",
                    "検索バーに入力するだけで、タイトル・作者・元作品・キャラクター・タグ・URL・メモの文字列一致（スペース区切り AND）と、ローカルの日本語 CLIP モデル・色調プロファイルによる意味・雰囲気検索を自動で組み合わせて表示します。");
                AddCard("\uE9D9", "オフライン AI 検索のコツ",
                    "DirectML（GPU）または CPU で完全にオフライン実行され、画像は外部へ送信されません。\n・色や雰囲気の例: 「夜空」「青い」「パステル」「淡い」「透明感」「暗い」「モノクロ」「夕焼け」\n・被写体の例: 「猫」「花」「海」「森」「女の子」「ファンタジー」");
                AddCard("\uE81E", "イラスト / 漫画の切り替え",
                    "一覧上部のサブヘッダーから「すべて / イラスト / 漫画」を切り替えられます。複数枚の画像や pixiv 漫画を取り込むと自動で「漫画」にプリセットされ、追加時や詳細インスペクタからいつでも変更できます。");
                AddCard("\uE8B9", "似たイラストを探す＆インデックス再構築",
                    "作品カードの右クリックメニューや詳細ペインの「似たイラストを探す」で、視覚特徴と色調が近い作品をランキング表示します。メニューの「AI検索インデックスを再構築」からいつでも再解析できます。");
                break;

            case "sync":
                AddSectionTitle("Google Drive 双方向同期");
                AddCard("\uE753", "Windows・macOS・Android 間の双方向同期",
                    "マイドライブの「Folio」フォルダを使い、作品画像・メタデータ・削除履歴（Tombstone）を端末間で双方向同期します（同期ボタンまたは Ctrl+Shift+S）。「イラスト / 漫画」の種別も互換タグ（イラスト / 漫画）として同期されるため、macOS・Android 版とそのまま共有できます。");
                AddCard("\uE8D7", "サインアウトとアカウント切り替え",
                    "同期設定画面の「サインアウト」または「アカウントを切り替え」を実行すると、OAuth トークンを失効（revoke）して同期状態もリセットされるため、別アカウントへ安全に切り替えられます。");

                var syncBtn = new Button { Content = "Google Drive 同期設定を開く..." };
                syncBtn.Click += (_, _) =>
                {
                    RequestedAction = HelpActionRequest.OpenSyncSettings;
                    Hide();
                };
                ContentPanel.Children.Add(syncBtn);
                break;

            case "shortcuts":
                AddSectionTitle("キーボードショートカット一覧");
                AddShortcutRow("作品を追加（ファイル選択）", "Ctrl + N / Ctrl + O");
                AddShortcutRow("X / pixiv リンクから追加", "Ctrl + L");
                AddShortcutRow("検索バーへフォーカス", "Ctrl + F");
                AddShortcutRow("前の画面に戻る / 次に進む", "Alt + ← / Alt + →");
                AddShortcutRow("Google Drive と同期", "Ctrl + Shift + S");
                AddShortcutRow("ビューア: 拡大 / 縮小 / 100%", "Ctrl + + / Ctrl + - / Ctrl + 0");
                AddShortcutRow("ビューア: 前後ページ（1ページ表示）", "← / →");
                AddShortcutRow("ビューア: 全画面表示 / 終了", "F11 / Esc");
                AddShortcutRow("ヘルプを開く", "F1 / Ctrl + ?");
                break;

            case "faq":
                AddSectionTitle("よくある質問・アプリ情報");
                AddCard("\uE72E", "pixiv にログインしても R-18 作品が取得できない",
                    "pixiv アカウント側の年齢制限コンテンツ表示設定が OFF になっている可能性があります。pixiv Web サイトの「設定 ＞ 閲覧と表示」で R-18 / R-18G の表示を許可した上で再度お試しください。");
                AddCard("\uE7BA", "SmartScreen の警告が表示された",
                    "個人開発・未署名ビルドのため初回起動時のみ Windows SmartScreen が表示されることがあります。「詳細情報」→「実行」を選択して起動してください。");
                AddCard("\uE896", "自動アップデートと SHA-256 検証",
                    $"現在バージョン: v{_vm.Updater.CurrentVersion} ({_vm.Updater.TargetArchitecture})\nGitHub Releases から最新バージョンを自動確認し、SHA-256 ハッシュを検証してから更新・再起動を行います。");

                var actionsRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 4, 0, 0) };
                var updateBtn = new Button { Content = "アップデートを確認..." };
                updateBtn.Click += (_, _) =>
                {
                    RequestedAction = HelpActionRequest.CheckUpdates;
                    Hide();
                };
                actionsRow.Children.Add(updateBtn);
                actionsRow.Children.Add(CreateLinkButton("Windows 版", "https://github.com/burugou05-wq/Folio-Windows"));
                actionsRow.Children.Add(CreateLinkButton("macOS 版", "https://github.com/burugou05-wq/Folio"));
                actionsRow.Children.Add(CreateLinkButton("Android 版", "https://github.com/burugou05-wq/Folio-Android"));
                ContentPanel.Children.Add(actionsRow);
                break;
        }
    }

    private void AddSectionTitle(string title)
    {
        ContentPanel.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 17,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 4)
        });
    }

    private void AddCard(string glyph, string title, string description)
    {
        var border = new Border
        {
            Padding = new Thickness(12),
            CornerRadius = new CornerRadius(8),
            Background = ThemeBrushes.Get(this, "SubtleFillColorSecondaryBrush"),
            BorderBrush = ThemeBrushes.Get(this, "ControlStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1)
        };

        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var icon = new FontIcon
        {
            Glyph = glyph,
            FontSize = 18,
            Foreground = ThemeBrushes.Get(this, "AccentFillColorDefaultBrush"),
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 2, 0, 0)
        };
        Grid.SetColumn(icon, 0);
        grid.Children.Add(icon);

        var textStack = new StackPanel { Spacing = 4 };
        textStack.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 13,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap
        });
        textStack.Children.Add(new TextBlock
        {
            Text = description,
            FontSize = 12,
            Foreground = ThemeBrushes.Get(this, "TextFillColorSecondaryBrush"),
            TextWrapping = TextWrapping.Wrap
        });
        Grid.SetColumn(textStack, 1);
        grid.Children.Add(textStack);

        border.Child = grid;
        ContentPanel.Children.Add(border);
    }

    private void AddShortcutRow(string label, string keys)
    {
        var border = new Border
        {
            Padding = new Thickness(12, 8, 12, 8),
            CornerRadius = new CornerRadius(6),
            Background = ThemeBrushes.Get(this, "SubtleFillColorSecondaryBrush")
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var labelText = new TextBlock
        {
            Text = label,
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(labelText, 0);
        grid.Children.Add(labelText);

        var keyBadge = new Border
        {
            Padding = new Thickness(9, 4, 9, 4),
            CornerRadius = new CornerRadius(5),
            Background = ThemeBrushes.Get(this, "SubtleFillColorTertiaryBrush"),
            Child = new TextBlock
            {
                Text = keys,
                FontSize = 11,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
            }
        };
        Grid.SetColumn(keyBadge, 1);
        grid.Children.Add(keyBadge);

        border.Child = grid;
        ContentPanel.Children.Add(border);
    }

    private static Button CreateLinkButton(string label, string url)
    {
        var btn = new Button { Content = label };
        btn.Click += async (_, _) =>
        {
            if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
            {
                await Launcher.LaunchUriAsync(uri);
            }
        };
        return btn;
    }
}
