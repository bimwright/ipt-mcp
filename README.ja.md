<!-- mcp-name: io.github.bimwright/ipt-mcp -->

<p align="center">
  <img src="https://raw.githubusercontent.com/bimwright/.github/master/assets/logos/ipt-mcp.png" alt="ipt-mcp" width="160" />
</p>

<h1 align="center">ipt-mcp</h1>

<p align="center">
  Autodesk Inventor 2022-2027 向けローカル Model Context Protocol (MCP) ゲートウェイ。
</p>

<p align="center">
  <a href="https://github.com/bimwright/ipt-mcp/actions/workflows/build.yml"><img src="https://github.com/bimwright/ipt-mcp/actions/workflows/build.yml/badge.svg" alt="build" /></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-Apache%202.0-blue.svg" alt="license" /></a>
  <a href="#対応バージョン"><img src="https://img.shields.io/badge/Inventor-2022--2027-F5A300" alt="Inventor 2022-2027" /></a>
  <a href="#ツール"><img src="https://img.shields.io/badge/MCP-155%20tools-6C47FF" alt="MCP 155 tools" /></a>
  <a href="https://github.com/bimwright/ipt-mcp/releases/latest"><img src="https://img.shields.io/github/v/release/bimwright/ipt-mcp" alt="latest release" /></a>
  <a href="https://bimwright.dev"><img src="https://img.shields.io/badge/website-bimwright.dev-0B5FFF" alt="website: bimwright.dev" /></a>
</p>

<p align="center">
  <a href="README.md">English</a> | <a href="README.vi.md">Tiếng Việt</a> | <a href="README.zh-CN.md">简体中文</a> | 日本語
</p>

## 概要

`ipt-mcp` は MCP 対応 AI クライアント（Claude、Antigravity、Codex、Grok Build、Pi、OpenCode、Devin、Kilo、Hermes、OpenClaw およびその他の stdio MCP クライアント）をローカルの Autodesk Inventor 2022-2027 セッションへネイティブ .NET API 経由で直接接続します。パラメトリックパーツ、アセンブリ、ネイティブ図面、Excel パラメータ連携、標準 iPart、シートメタル、iLogic、C# スクリプトをクラウド中継なしでローカル実行できます。

| 項目 | 詳細 |
|---|---|
| ホストアプリ | Autodesk Inventor 2022-2027 (Windows) |
| アーキテクチャ | .NET 10 MCP stdio サーバー + 年次インプロセス Inventor アドイン（STA マーシャリング） |
| ローカル通信 | Loopback TCP (2022-2024) / Named Pipe (2025-2027)、セッショントークン認証 |
| ツール構成 | 19 ツールセット計 155 型付きツール（`--disable-send-code` 時は 149）、C# と ToolBaker 対応 |
| 安全制御 | `--read-only` モード（41 読み取り専用ツール）、明示的 PID/ドキュメント固定、出力予算、チェックポイント |
| MCP プロトコル | MCP stdio（Tools、Prompts、明示的な権限アノテーション、応答サイズ予算） |
| ライセンス | Apache-2.0 |

## 主な機能

| 領域 | できること |
|---|---|
| パラメトリックパーツとスケッチ | 2D スケッチ、線・円・円弧・矩形・テキスト・拘束・スケッチ点寸法の作成。押し出し、回転、ロフト、スイープ、フィレット、面取り、穴、パターン、結合、JSON レシピによる一括生成（`inventor_create_part`、`inventor_build_solids`）。 |
| パラメータ、iProperty、Excel、iPart | モデル/ユーザーパラメータの読み書き、`.xlsx` パラメータ表のリンクと再読み込み、iProperty と質量特性の取得、標準 iPart ファクトリと Excel カタログの管理。 |
| アセンブリと数値検証 | 単体/一括コンポーネント配置、iMate 作成、拘束追加、デザインビューと外観設定。BOM、自由度（DOF）、拘束健全性、干渉、最小クリアランス距離の検証。 |
| ネイティブ図面 | `.idw`/`.dwg` シート、ベース/投影/断面/詳細ビュー、関連寸法、バルーン、注記、記号、カスタムテーブル、ビュースケッチ、ローカルスタイル、PNG キャプチャ、PDF/DWG/DXF 出力。 |
| シートメタルと iLogic | 板金パーツ、フェイス、フランジ、カット、板厚上書き、試行展開、フラットパターン作成。既存内部/外部 iLogic ルール実行、コマンド実行、アンドゥ。 |
| エクスポートと視覚確認 | カメラ・表示状態制御、多角度 PNG キャプチャ、軽量エンベロープ派生、STEP、STL（ドキュメント全体、または OpenFOAM などの CFD 向けにボディごとの名前付きソリッド）、ACIS SAT（Revit 連携）、DXF エクスポート。 |
| C# スクリプト、ToolBaker、ホスト UI | 同期 Roslyn C#（`inventor_send_code`）と再利用コードモジュール、ToolBaker による反復ワークフロー化、WPF アクティビティ通知、コマンド履歴、タスクレポート保存。 |

## ショーケース

[![ipt-mcp で作成したネイティブ Inventor 図面：アセンブリ図・分解図・断面図・詳細図・寸法・部品表・BIMwright タイトルブロック](.github/assets/showcase/inventor-assembly-drawing.png)](.github/assets/showcase/inventor-assembly-drawing.png)

*Autodesk Inventor 2027 上で `ipt-mcp` ワークフローと人のレビューにより作成したネイティブ機械アセンブリおよび据付図面（15 ビュー、111 ネイティブ寸法、21 アイテムタグ、2 部品表、カスタムタイトルブロック）。クリックで原寸表示（`4096 x 2893`）。*

ベンチマーク記録と検証範囲：[docs/benchmarks/README.md](docs/benchmarks/README.md)（[v0.2.1 Inventor 2027 実機記録](docs/benchmarks/v0.2.1-inventor-2027.md)）。

すぐに試せるプロンプト例：

- "アクティブなアセンブリの BOM を確認し、エラー拘束を一覧表示し、干渉チェックと 5 mm 未満のクリアランスを要約してください。"
- "ユーザーパラメータで 4 穴ボルトパターンを駆動する mm 単位のパラメトリックブラケットを作成し、質量特性を報告してください。"
- "`C:/parts/flange.xlsx` を `A6` からアクティブパーツへリンクし、パラメータの読み戻しを検証して等角プレビューをキャプチャしてください。"
- "アクティブ図面のシートとビューを確認し、ローカル寸法スタイルを整えてシート 1 を PNG に出力してください。"

## クイックスタート

### 方法 1：AI エージェントによる自動インストール

ローカル端末アクセス権を持つ AI エージェント（Claude、Antigravity、Codex、Grok Build、Pi、OpenCode、Devin、Kilo、Hermes、OpenClaw など）に次を貼り付けます：

```text
Check the current version of Inventor in this PC and install the BIMwright ipt-mcp latest release for me
```

### 方法 2：手動インストール（Windows Setup または PowerShell ZIP）

**Windows Setup（.exe、v2.6.1 以降）：** [GitHub Releases](https://github.com/bimwright/ipt-mcp/releases/latest) から `IptMcp.Setup-<tag>-win-x64.exe` をダウンロードし、Inventor を終了してから実行し、Inventor のバージョンと接続する AI アプリを選択します。管理者権限は不要です。まだコード署名がないため、実行前に Windows が確認を求めた場合は `.sha256` ファイルと照合してください。削除するには **Windows の設定 -> アプリ -> インストールされているアプリ -> ipt-mcp** を開きます。

**PowerShell Setup ZIP：**

1. **最新リリースを取得：** [GitHub Releases](https://github.com/bimwright/ipt-mcp/releases/latest) から `IptMcp.Setup-<tag>-win-x64.zip`（および検証用 `.zip.sha256`）をダウンロードして展開します。
2. **インストーラーを実行：** Inventor を閉じ、展開フォルダで PowerShell を開き、`-WhatIf` で確認後に実行します：

```powershell
powershell -ExecutionPolicy Bypass -File .\install.ps1 -WhatIf
powershell -ExecutionPolicy Bypass -File .\install.ps1
```

3. **ソースからビルドして導入：** リポジトリをクローンし、サーバーをビルド（Inventor 不要）または アドインのバンドルを作成し（こちらも Inventor 不要。`-Years` で Inventor の年を限定）、`install.ps1` を実行します：

```powershell
git clone https://github.com/bimwright/ipt-mcp.git
cd ipt-mcp
dotnet build src/server -c Release
pwsh -NoProfile -File .\scripts\package-client-setup.ps1 -Years 2026
powershell -ExecutionPolicy Bypass -File .\scripts\install.ps1
```

**動作確認：** AI クライアントに `%LOCALAPPDATA%\Bimwright\ipt-mcp\server\current\ipt-mcp.exe` を設定して再起動し、Inventor でファイルを開いて `inventor_get_document_info` を実行します。

**エージェントが Inventor を見つけられない場合：** Inventor は許可されるまで新しいアドインをブロックし、通知が出ないこともあります。Inventor で **Tools > Add-Ins** を開き、**Bimwright Inventor MCP &lt;年&gt;** を選択し、**Block** をオフ、**Loaded/Unloaded** と **Load Automatically** をオンにして **OK** をクリックし、Inventor を再起動します。

詳細な導入手順（チェックサム検証、アップグレード、アンインストール、ソースビルド、クライアント設定）：[docs/install.md](docs/install.md) | [docs/mcp-client-wiring.md](docs/mcp-client-wiring.md)。

## アーキテクチャ

```text
AI Client (Claude / Antigravity / Codex / Grok Build / Pi / OpenCode / ...)
  |  MCP over stdio
  v
Bimwright.Ipt.Server (.NET 10 コンソールゲートウェイ / Inventor SDK 不要)
  |  Loopback TCP (2022-2024) または Named Pipe (2025-2027) + セッショントークン
  v
Bimwright.Ipt.Plugin.InvNN (Inventor.exe 内インプロセス年次アドイン)
  |  InventorStaDispatcher (非表示 WinForms による STA スレッドマーシャリング)
  v
Autodesk Inventor .NET API (2022-2027)
```

- 2 つのローカル Windows プロセス：MCP サーバーは Inventor なしでビルド・テスト可能。年次アドインは共通 `src/shared/**` を実際の `Autodesk.Inventor.Interop.dll` に対してコンパイルします。
- STA スレッドセーフ：Inventor には Revit の `ExternalEvent` がないため、`InventorStaDispatcher` でメイン STA へ安全に転送し、WPF 通知は専用の別 STA UI スレッドで動作します。
- 詳細設計、インスタンス検出、ワイヤープロトコル：[ARCHITECTURE.md](ARCHITECTURE.md)。

## 対応バージョン

| バージョン | ターゲットフレームワーク | 通信方式 | 検証状況 |
|---|---|---|---|
| 2022-2023 | `net48` | Loopback TCP | Autodesk Inventor API 参照アセンブリでビルド検証済み（実機未検証） |
| 2024 | `net48` | Loopback TCP | 実機検証済み（共通ソースから年次シェルをビルド） |
| 2025-2026 | `net8.0-windows7.0` | Named Pipe | 実機検証済み（Windows ループバックファイアウォール警告を回避） |
| 2027 | `net10.0-windows7.0` | Named Pipe | 実機検証済み（ネイティブ .NET 10 ターゲット、`UseInventorAssemblyContext`） |

リリースパッケージには 2022-2027 の全 6 年次アドインが同梱されます（`manifest.json` に記載）。実機検証済みは Inventor `2024-2027` で、`2022-2023` はビルド検証のみです。常に 4 桁の西暦（`2022-2027`）を使用してください。

## ツール

| ツールセット | 標準 | 読取専用 | 総数 | 例 |
|---|---:|---:|---:|---|
| `meta` | はい | 3 | 6 | `inventor_list_available_targets`, `inventor_get_current_target`, `inventor_switch_target`, `inventor_get_workflow`, `inventor_save_skill` |
| `query` | はい | 12 | 12 | `inventor_health`, `inventor_get_document_state`, `inventor_list_bodies`, `inventor_probe_brep` |
| `document` | はい | 0 | 12 | `inventor_new_part`, `inventor_open_document`, `inventor_save_document`, `inventor_save_checkpoint` |
| `parameters` | はい | 3 | 7 | `inventor_list_parameters`, `inventor_set_parameter`, `inventor_link_excel_table`, `inventor_reload_excel_table` |
| `properties` | はい | 3 | 4 | `inventor_get_iproperty`, `inventor_set_iproperty`, `inventor_list_iproperty_sets`, `inventor_get_mass_properties` |
| `sketch` | はい | 0 | 11 | `inventor_create_sketch`, `inventor_draw_rectangle`, `inventor_add_sketch_point_dimension`, `inventor_close_sketch` |
| `feature` | はい | 0 | 17 | `inventor_extrude`, `inventor_fillet`, `inventor_hole`, `inventor_create_part`, `inventor_build_solids`, `inventor_batch_execute` |
| `export` | はい | 1 | 12 | `inventor_capture_view`, `inventor_export_step`, `inventor_export_sat`, `inventor_export_dxf`, `inventor_view_fit` |
| `assembly` | はい | 0 | 9 | `inventor_place_occurrence`, `inventor_place_occurrences`, `inventor_add_constraint`, `inventor_create_design_view` |
| `assembly_query` | はい | 7 | 7 | `inventor_audit_model`, `inventor_get_assembly_bom`, `inventor_list_constraints`, `inventor_check_interference`, `inventor_measure_min_distance` |
| `drawing_query` | はい | 2 | 2 | `inventor_get_drawing_info`, `inventor_find_view_geometry` |
| `drawing` | はい | 0 | 20 | `inventor_new_drawing`, `inventor_add_drawing_view`, `inventor_add_section_view`, `inventor_add_drawing_dimension`, `inventor_export_drawing` |
| `sheet_fabrication_query` | はい | 1 | 1 | `inventor_sheet_fabrication_info` |
| `sheet_fabrication` | はい | 0 | 7 | `inventor_new_sheet_fabrication_part`, `inventor_sheet_fabrication_flange`, `inventor_flat_pattern`, `inventor_unwrap_try` |
| `ilogic` | はい | 4 | 8 | `inventor_ilogic_list_rules`, `inventor_ilogic_run_rule`, `inventor_list_commands`, `inventor_undo` |
| `ipart` | はい | 1 | 8 | `inventor_get_ipart_info`, `inventor_create_ipart_factory`, `inventor_sync_ipart_excel`, `inventor_generate_ipart_members` |
| `code` | はい | 1 | 6 | `inventor_send_code`, `inventor_save_code_module`, `inventor_list_code_modules`, `inventor_ilogic_upsert_rule` |
| `toolbaker` | はい | 3 | 3 | `inventor_list_baked_tools`, `inventor_list_bake_suggestions`, `inventor_create_bake_issue_draft` |
| `toolbaker_write` | はい | 0 | 3 | `inventor_run_baked_tool`, `inventor_accept_bake_suggestion`, `inventor_dismiss_bake_suggestion` |

標準起動（`--toolsets all`）で **155 ツール** を公開します（`--disable-send-code` 時は **149**、`--read-only` 時は **41**）。`--toolsets <csv>` で絞り込めます。
全 155 ツール一覧：[docs/tools.md](docs/tools.md)。ベンチマーク：[docs/benchmarks/README.md](docs/benchmarks/README.md)。

## 安全性と権限

- セッションごとのランダムトークンで認証されるローカルループバック通信（meta ツールはトークンを返しません）。
- 書き込み前に明示的な PID とアクティブドキュメント確認が必要です（`inventor_switch_target(target="pid:<n>", verify=true)`）。
- `--read-only` は登録時に全書き込みおよびコード実行ツールを除外し、41 個の読み取り専用ツールのみを残します。
- `inventor_send_code` と iLogic ソース編集は `--disable-send-code` およびホスト側スイッチ `BIMWRIGHT_INVENTOR_PLUGIN_DISABLE_SEND_CODE=1` で無効化できます。
- 広範なワイルドカード `mcp__ipt-mcp__*` は承認せず、[docs/safety.md](docs/safety.md) のテスト検証済み 41 ツール読み取り専用許可リストを使用してください。
- セキュリティ詳細、自動モード、ToolBaker、出力予算、オプトインログ：[docs/safety.md](docs/safety.md) | [docs/configuration.md](docs/configuration.md) | [docs/toolbaker.md](docs/toolbaker.md)。

## ドキュメント

| ドキュメント | 内容 |
|---|---|
| [ARCHITECTURE.md](ARCHITECTURE.md) | プロセス構成、STA マーシャリング、検出、Roslyn スクリプト、通信プロトコル |
| [AGENTS.md](AGENTS.md) | AI エージェント向け導入、更新検証、運用ルール |
| [docs/install.md](docs/install.md) | Setup ZIP、チェックサム、更新、アンインストール、ソースビルド |
| [docs/mcp-client-wiring.md](docs/mcp-client-wiring.md) | Claude、Antigravity、Codex、Grok Build、Pi、OpenCode、Devin、Kilo、Hermes、OpenClaw 設定 |
| [docs/tools.md](docs/tools.md) | 全 155 MCP ツールカタログ、ドキュメント指定、セレクタ、ダイアログ動作 |
| [docs/configuration.md](docs/configuration.md) | CLI フラグ、環境変数、出力予算、スピルファイル、呼び出しログ |
| [docs/safety.md](docs/safety.md) | ターゲット固定、41 ツール読み取り専用許可リスト、権限、C#/iLogic ポリシー、ヘルス |
| [PRIVACY.md](PRIVACY.md) | テレメトリなし、GitHub 更新確認の無効化、ローカル保存データ一覧、AI クライアント境界 |
| [docs/host-ui.md](docs/host-ui.md) | スマート WPF アクティビティ通知、タスクレポート、リボントグル、コマンド履歴 |
| [docs/workflows.md](docs/workflows.md) | パーツ、Excel 表、iPart、アセンブリ、図面、板金ワークフローとスモークチェック |
| [docs/toolbaker.md](docs/toolbaker.md) | ToolBaker ライフサイクル、ディスパッチ制限、コードモジュール |
| [docs/benchmarks/README.md](docs/benchmarks/README.md) | 公開ベンチマーク記録と検証範囲 |
| [CHANGELOG.md](CHANGELOG.md) | バージョン履歴とリリースノート |

問題・フィードバック：<https://bimwright.dev/feedback>

## bimwright ファミリー

| リポジトリ | 対象 | ライセンス |
|---|---|---|
| [rvt-mcp](https://github.com/bimwright/rvt-mcp) | Autodesk Revit 2022-2027 MCP ゲートウェイ | Apache-2.0 |
| [dwg-mcp](https://github.com/bimwright/dwg-mcp) | Autodesk AutoCAD 2022-2027 MCP ゲートウェイ | Apache-2.0 |
| [nwd-mcp](https://github.com/bimwright/nwd-mcp) | Autodesk Navisworks Manage 2022-2027 MCP ゲートウェイ | Apache-2.0 |
| [ipt-mcp](https://github.com/bimwright/ipt-mcp) | Autodesk Inventor 2022-2027 MCP ゲートウェイ（本リポジトリ） | Apache-2.0 |
| [bim-wiki](https://github.com/bimwright/bim-wiki) | バイリンガル BIM ナレッジベース（ISO 19650 およびベトナム BIM 規制） | CC-BY-SA 4.0 |

## ライセンス

[Apache License 2.0](LICENSE)。Autodesk および Inventor は Autodesk, Inc. の登録商標です。bimwright は独立したオープンソースプロジェクトであり、Autodesk, Inc. と提携・後援・承認の関係にはありません。
