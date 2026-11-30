# QuotaBar for Windows

Codex・Claude Code・Google Antigravityの5時間／週間の使用枠を、Windows 11のタスクバーにアイコンと短い横バーで表示するアプリです。
macOS版 [akiRAM2/QuotaBar](https://github.com/akiRAM2/QuotaBar) のWindows移植です（`0bcad4f` 時点の機能に対応）。

- 詳細画面の「使用量／残量」で、タスクバーと詳細画面の数値・バーを一緒に切り替えます。選択は再起動後も保持します。
- 警告色は残量基準です。詳細画面のクレジットと終了ボタンの上にある「警告色の設定」を開くと、黄色・赤色に切り替わる割合を設定できます。初期値は黄色25%以下、赤色10%以下です。設定はタスクバーと詳細画面に共通で適用され、再起動後も保持します。
- 各サービスの見出し行に「ドラッグハンドル・アイコン・名前 → 表示トグル → 更新間隔 → 最終更新時刻」を配置しています。表示と自動更新は1つのスイッチでON/OFFします。更新間隔は5・10・15・20・30・60分から選べ、初期値はON・10分です。以前の1分設定は10分に切り替わります。
- サービスカードの見出しを上下にドラッグすると表示順を並び替えられます（見出し右クリックの「上へ移動／下へ移動」にも対応）。並び順はタスクバーの左右表示にも連動し、再起動後も保持します。
- タスクバーで非表示のサービスは自動更新も停止し、詳細画面ではアイコン・名前・表示トグルだけに折りたたみます。全サービスを非表示にした場合も「QB」から設定を開けます。
- 上部の更新ボタンは表示中のサービスをまとめて更新します。起動時・スリープ復帰時も、表示OFFのサービスには自動でアクセスしません。
- AntigravityはGemini枠、Claude/GPT枠など、公式CLIが返すモデル枠を選択できます。
- タスクバーの表示にマウスを乗せると、表示中のサービスの5時間・週間の使用枠がいつリセットされるかだけを表示します（並び順は表示順と同じ）。
- 左クリックで残り時間、リセット日時、最終取得時刻を表示します。右クリックで「詳細画面を開く／アプリを終了」。小さい画面ではスクロールし、画面端では位置を補正します。
- オプションメニュー（…）からログイン時の自動起動を設定できます。

`—` は未取得・期限切れ、`*` は古い値・取得エラーです。取得できなかった使用枠を0%と推定しません。

## スクリーンショット

表示例の数値はサンプルです。

![タスクバーの表示例（ダーク）](docs/screenshots/taskbar-dark.png)

![タスクバーの表示例（ライト）](docs/screenshots/taskbar-light.png)

マウスを乗せると、各サービスのリセット日時を表示します。

<img src="docs/screenshots/taskbar-tooltip.png" alt="タスクバーにマウスを乗せたときのリセット日時の表示" width="385">

<img src="docs/screenshots/details.png" alt="詳細画面" width="390">

<details>
<summary>警告色の設定を開き、Antigravityを非表示にした例</summary>

<img src="docs/screenshots/details-expanded.png" alt="警告色の設定を開いた詳細画面" width="390">

</details>

## タスクバーへの表示方法

Windows 11にはタスクバーへ独自の領域を埋め込む仕組み（デスクバンド）がないため、タスクバー（`Shell_TrayWnd`）をオーナーにした枠なしの小さなウィンドウを、タスクバーの上に重ねて表示します。

- 位置はUIオートメーションでタスクバー上のボタンの位置を調べて決めます。通知領域の左に収まればそこに、収まらなければ一番広い空き（例: ウィジェットとスタートボタンの間）に置きます。
- タスクバーのライト／ダークに合わせて文字色を変えます。全画面アプリの表示中と、タスクバーの自動非表示中は隠れます。
- 非公式な方法のため、Windowsの更新で見た目が崩れる可能性があります。

## 必要な環境

- Windows 11
- 利用するサービスの公式CLIとログイン済みアカウント
  - Codex: `codex`（npm版は同梱のネイティブ `codex.exe` を直接使います）
  - Claude Code: `claude`（`%USERPROFILE%\.local\bin\claude.exe` またはPATH）。`claude --safe-mode --tools "" --print /usage` に対応したバージョン
  - Antigravity: `agy`（`%USERPROFILE%\.local\bin\agy.exe` またはPATH）。`agy --print /usage` に対応したバージョン
- ソースからビルドする場合は .NET 10 SDK

従量課金APIの利用額やコンテキスト使用率を表示するアプリではありません。

## インストール

**[最新版をダウンロード（QuotaBar-win-x64.zip）](https://github.com/akiRAM2/QuotaBar_Windows/releases/latest/download/QuotaBar-win-x64.zip)**
（変更点は [最新のリリースページ](https://github.com/akiRAM2/QuotaBar_Windows/releases/latest) を参照）

zip を展開し、`QuotaBar.exe` を起動します。.NETランタイムを同梱しているので、別途インストールは不要です。

コード署名をしていないため、初回起動時にSmartScreenの警告が出る場合があります。「詳細情報」→「実行」で起動できます。

### ソースからビルド

```powershell
powershell -ExecutionPolicy Bypass -File scripts\build.ps1
powershell -ExecutionPolicy Bypass -File scripts\install.ps1
```

インストール先は `%LOCALAPPDATA%\Programs\QuotaBar\QuotaBar.exe` です。

## 使用量の取得

- **Codex:** 公式CLIの `app-server --stdio` に `initialize` → `account/rateLimits/read` だけを送ります。300分と10080分の使用枠を識別します。
- **Claude Code:** 公式CLIの非対話 `/usage` を、safe modeでツールをすべて無効にし、専用作業フォルダーで実行します。Windows版CLIの `Nov 30, 4:39pm (Asia/Tokyo)` 形式のリセット日時にも対応しています。ログイン状態は `claude auth status` で確認します。
- **Antigravity:** 公式CLIの非対話 `/usage` が返す、モデル枠別の5時間・週間の残量を使います。リセット時刻が未提供の場合は推測しません。

アプリは認証トークンを取り出しません。各公式CLIが自身のログイン情報を使います。モデルに通常の質問を送って使用量を取得することもありません。

使用率、リセット時刻、取得日時とAntigravityのモデル枠、アプリの設定だけを `%LOCALAPPDATA%\QuotaBar\` に保存します。CLIの生出力や認証情報は保存しません。

## 診断とテスト

```powershell
powershell -ExecutionPolicy Bypass -File scripts\test.ps1
```

```powershell
& "$env:LOCALAPPDATA\Programs\QuotaBar\QuotaBar.exe" --diagnose | Out-Host
```

診断は各サービスの使用枠を表示します。CLI未インストール・未ログイン・取得失敗の場合はエラーが表示されます。

プレビュー用に `--render-status-preview <png> [--light] [--usage-view] [--hide-all] [--with-tooltip] [--exhausted-preview]`、`--render-preview <png> [--polling-preview] [--expanded-settings]`、起動直後に詳細画面を開く `--show` があります。

## ライセンス

ソースコード・スクリプト・テスト・ドキュメントは [MIT License](LICENSE) です。サービスアイコンの図形を収めた `src/QuotaBar/Artwork/ServiceArtwork.cs` と各社の商標は対象外です。MITライセンスによってアイコンの利用・再配布が許可されるわけではありません。詳しくは [LICENSE-SCOPE.md](LICENSE-SCOPE.md) を参照してください。

## 公式資料

- [Codex App Server](https://learn.chatgpt.com/docs/app-server)
- [Claude Code CLI](https://code.claude.com/docs/en/cli-reference)
- [Antigravityの使用枠](https://antigravity.google/docs/cli/commands/usage)
