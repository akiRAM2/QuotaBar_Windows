# QuotaBar for Windows

Codex・Claude Code・Google Antigravityの5時間／週間の使用枠を、Windows 11のタスクバーにアイコンと短い横バーで表示するアプリです。
macOS版はこちら☞ [akiRAM2/QuotaBar](https://github.com/akiRAM2/QuotaBar)

## 📥 [最新版をダウンロード](https://github.com/akiRAM2/QuotaBar_Windows/releases/latest/download/QuotaBar-win-x64.zip)

`QuotaBar-win-x64.zip` を展開して `QuotaBar.exe` を起動するだけ。変更点は [最新のリリースページ](https://github.com/akiRAM2/QuotaBar_Windows/releases/latest) へ。

## 主な機能

スクリーンショットの数値はサンプルです。

### タスクバーに使用枠を表示

<img src="docs/screenshots/taskbar-dark.png" alt="タスクバーの表示例（ダーク）" width="385">

サービスごとに、5時間（`5h`）と週間（`W`）の使用枠を短いバーと%で表示します。

- 警告色は残量基準です。初期値は残り25%以下で黄色、10%以下で赤色。
- `—` は未取得・期限切れ、`*` は古い値・取得エラーです。取得できなかった使用枠を0%と推定することはありません。
- **左クリック**で詳細画面を開きます。**右クリック**で「詳細画面を開く／アプリを終了」。

<img src="docs/screenshots/taskbar-light.png" alt="タスクバーの表示例（ライト）" width="385">

タスクバーのライト／ダークに合わせて文字色が変わります。

### マウスを乗せるとリセットまでの残り時間を表示

<img src="docs/screenshots/taskbar-tooltip.png" alt="タスクバーにマウスを乗せたときのリセットまでの残り時間の表示" width="385">

表示中のサービスごとに、5時間・週間の使用枠があと何日何時間何分でリセットされるかだけを表示します。並び順はタスクバーの表示順と同じです。

### 使い切ったら赤で表示

<img src="docs/screenshots/taskbar-exhausted.png" alt="Claude Codeの使用枠を使い切ったときの表示" width="385">

残りが0%になると、バー全体と数字が赤になります。

### 詳細画面

<img src="docs/screenshots/details.png" alt="詳細画面" width="390">

タスクバーをクリックすると開きます。

- 各枠の残り（または使用量）、リセットまでの残り時間とリセット日時を表示します。
- **使用量／残量**の切り替えは、タスクバーと詳細画面の両方に効きます。
- 各サービスの見出しに、表示スイッチ・更新間隔・最終更新時刻があります。更新間隔は5・10・15・20・30・60分（初期値は10分）です。
- **見出しを上下にドラッグすると表示順を並び替えられます**（右クリックの「上へ移動／下へ移動」でも可）。タスクバーの並びにも連動します。
- 上部の更新ボタンは、表示中のサービスをまとめて更新します。オプションメニュー（…）から、ログイン時の自動起動を設定できます。
- AntigravityはGemini枠、Claude/GPT枠など、公式CLIが返すモデル枠を選べます。
- GitHubに新しい版が出ていると、上部に「新しい版があります」とリリースページへのリンクを出します。確認は起動時に1回だけで、ダウンロードや入れ替えは自動ではしません。いまの版は画面の一番下に出ます。

### サービスの表示切り替えと警告色の設定

<img src="docs/screenshots/details-expanded.png" alt="Antigravityを非表示にし、警告色の設定を開いた詳細画面" width="390">

- 表示と自動更新は1つのスイッチでON/OFFします。OFFにしたサービス（この例ではAntigravity）は自動更新も止まり、見出しだけに折りたたまれます。
- 「警告色の設定」を開くと、黄色・赤色に切り替わる残量の割合を変えられます。タスクバーと詳細画面に共通で効きます。

設定はすべて再起動後も保持します。起動時・スリープ復帰時も、表示OFFのサービスには自動でアクセスしません。全サービスを非表示にした場合も「QB」から設定を開けます。

## インストール

1. **[最新版の QuotaBar-win-x64.zip](https://github.com/akiRAM2/QuotaBar_Windows/releases/latest/download/QuotaBar-win-x64.zip)** をダウンロードして展開します。
2. `QuotaBar.exe` を起動します。.NETランタイムを同梱しているので、別途インストールは不要です。
3. 使うサービスの公式CLIを入れて、ログインしておきます（下の「必要な環境」を参照）。

> [!NOTE]
> コード署名をしていないため、初回起動時にSmartScreenの警告が出る場合があります。「詳細情報」→「実行」で起動できます。

### ソースからビルド

```powershell
powershell -ExecutionPolicy Bypass -File scripts\build.ps1
powershell -ExecutionPolicy Bypass -File scripts\install.ps1
```

インストール先は `%LOCALAPPDATA%\Programs\QuotaBar\QuotaBar.exe` です。ビルドには .NET 10 SDK が必要です。

## 必要な環境

- Windows 11
- 利用するサービスの公式CLIと、ログイン済みのアカウント

| サービス | CLI | 探す場所・対応バージョン |
|---|---|---|
| Codex | `codex` | PATH。npm版は同梱のネイティブ `codex.exe` を直接使います |
| Claude Code | `claude` | `%USERPROFILE%\.local\bin\claude.exe` またはPATH。`claude --safe-mode --tools "" --print /usage` に対応したバージョン |
| Antigravity | `agy` | `%USERPROFILE%\.local\bin\agy.exe` またはPATH。`agy usage` に対応したバージョン |

従量課金APIの利用額やコンテキスト使用率を表示するアプリではありません。

## タスクバーへの表示方法

Windows 11にはタスクバーへ独自の領域を埋め込む仕組み（デスクバンド）がないため、タスクバー（`Shell_TrayWnd`）をオーナーにした枠なしの小さなウィンドウを、タスクバーの上に重ねて表示します。

- 位置はUIオートメーションでタスクバー上のボタンの位置を調べて決めます。通知領域の左に収まればそこに、収まらなければ一番広い空き（例: ウィジェットとスタートボタンの間）に置きます。
- タスクバーのライト／ダークに合わせて文字色を変えます。全画面アプリの表示中と、タスクバーの自動非表示中は隠れます。
- 非公式な方法のため、Windowsの更新で見た目が崩れる可能性があります。

## 使用量の取得

- **Codex:** 公式CLIの `app-server --stdio` に `initialize` → `account/rateLimits/read` だけを送ります。300分と10080分の使用枠を識別します。インストール済みデスクトップアプリを含めて `codex.exe` を探し、画面を出さずに直接起動します。Codexの取得では `.cmd`・`.bat` ランチャーを使いません。
- **Claude Code:** 公式CLIの非対話 `/usage` を、safe modeでツールをすべて無効にし、専用作業フォルダーで実行します。取得するプロセス内だけ自動更新を無効にします。Windows版CLIの `Nov 30, 4:39pm (Asia/Tokyo)` 形式のリセット日時にも対応しています。ログイン状態は `claude auth status` で確認します。
- **Antigravity:** 公式CLIの使用量取得専用コマンド `agy usage` が返す、モデル枠別の5時間・週間の残量を使います。取得するプロセス内だけ `AGY_CLI_DISABLE_AUTO_UPDATE=true` を設定し、自動更新とそのバージョン確認を起動しません。このCLIでは値は文字列 `true` が必要です（`1` は無効）。普段のAntigravityの更新設定は変更しません。リセット時刻が未提供の場合は推測しません。

### プライバシー

- アプリは認証トークンを取り出しません。各公式CLIが自身のログイン情報を使います。
- モデルに通常の質問を送って使用量を取得することはありません。
- 新しい版の確認では、GitHubの公開API（`api.github.com/repos/akiRAM2/QuotaBar_Windows/releases/latest`）に、アプリの版だけを付けて問い合わせます。使用量や設定は送りません。
- `%LOCALAPPDATA%\QuotaBar\` に保存するのは、使用率・リセット時刻・取得日時・Antigravityのモデル枠・アプリの設定だけです。CLIの生出力や認証情報は保存しません。

## 診断とテスト

```powershell
powershell -ExecutionPolicy Bypass -File scripts\test.ps1
```

```powershell
& "$env:LOCALAPPDATA\Programs\QuotaBar\QuotaBar.exe" --diagnose | Out-Host
```

診断は各サービスの使用枠を表示します。CLI未インストール・未ログイン・取得失敗の場合はエラーが表示されます。

<details>
<summary>プレビュー用のオプション</summary>

- `--render-status-preview <png> [--light] [--usage-view] [--hide-all] [--with-tooltip] [--exhausted-preview]` … タスクバー表示の画像
- `--render-preview <png> [--polling-preview] [--expanded-settings]` … 詳細画面の画像
- `--show` … 起動直後に詳細画面を開く

</details>

## ライセンス

ソースコード・スクリプト・テスト・ドキュメントは [MIT License](LICENSE) です。

サービスアイコンの図形を収めた `src/QuotaBar/Artwork/ServiceArtwork.cs` と各社の商標は対象外です。MITライセンスによってアイコンの利用・再配布が許可されるわけではありません。詳しくは [LICENSE-SCOPE.md](LICENSE-SCOPE.md) を参照してください。

## 公式資料

- [Codex App Server](https://learn.chatgpt.com/docs/app-server)
- [Claude Code CLI](https://code.claude.com/docs/en/cli-reference)
- [Antigravityの使用枠](https://antigravity.google/docs/cli/commands/usage)
