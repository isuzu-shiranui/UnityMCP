# Unity MCP 統合フレームワーク

[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](https://opensource.org/licenses/MIT)
![Unity](https://img.shields.io/badge/Unity-2022.3%E2%80%93Unity6-black.svg)
![.NET](https://img.shields.io/badge/.NET-10-purple.svg)
![GitHub Stars](https://img.shields.io/github/stars/isuzu-shiranui/UnityMCP?style=social)

[English Version](./README.en.md) | [Tiếng Việt](./README.vi.md)

Unity Editor 自身が MCP サーバーです。別プロセスは起動しません。MCP クライアントは、Editor が公開する Streamable HTTP エンドポイント `http://127.0.0.1:<port>/mcp` に直接接続します。

- **追加のランタイム不要**: サーバー用のプロセスがないので、Node や Python や .NET ランタイムを別に用意する必要はありません。CLI の `isuzu-unity-cli` もネイティブバイナリです（`dotnet tool` で入れる場合だけ .NET 10 SDK が要ります）。
- **ローカルで完結**: Editor 側はテレメトリを送らず、クラウドを経由しません。CLI が外部に問い合わせるのは、`doctor` / `update` で新バージョンを確認するときだけです。
- **全リクエストに認証**: `127.0.0.1` にだけバインドし、`OPTIONS` を除く全リクエストに bearer token が必要です。プレイヤービルドには、Development Build を含めて一切含まれません。
- **MCP と CLI は同じコードパス**: CLI からも MCP クライアントと同じツールを、同じコードパスで呼べます。人が手で実行しても、スクリプトから呼んでも同じです。画像ファイルだけを扱う `render_compare` と `save_path` 付きの `render_sheet` は CLI の中で処理しますが、返る数値と画像の中身は同じです。

Claude Code、Cursor、Codex、Gemini CLI、VS Code、Claude Desktop で動作を確認しています。ツールは C# の static メソッドに `[McpTool]` を付けるだけで定義できます。

はじめて使う方は、図つきの導入ガイド [Unity MCP のはじめかた](https://unity-mcp.shiranui-isuzu.dev/) から始めてください。

## 別プロセス型の構成との違い

|  | Unity MCP | 別プロセス型の一般的な構成 |
|---|---|---|
| サーバー | Editor 自身。別プロセスなし | MCP サーバーのプロセスを別途起動・常駐させる |
| 認証 | 全リクエストに bearer token 必須、`127.0.0.1` のみ | 構成による |
| テレメトリ / クラウド | Editor 側はテレメトリなし、クラウド中継なし | テレメトリが既定でオンの例や、クラウド経由が既定の例があります |
| CLI | MCP と同じコードパス・同じツール | 別実装か、無いことが多い |
| Undo | オーサリングコール 1 回 = Undo 1 操作 | ツールごとに異なる |
| 変更後の確認 | `verify` 1 回で再コンパイル → エラー収集 → コンソール確認（`--test` でテストも） | 手順を利用者が組み合わせる |
| 描画診断 | 実効値・GPU の統計・キャプチャの数値比較 | スクリーンショット中心 |
| VRChat | VPM リポジトリ（VCC / ALCOM）、Git 不要 | git URL のみのことが多い |

右の列は一般的な傾向で、個々の実装によって異なります。

## 必要条件

- Unity Editor 2022.3 以降。EditMode テストスイートは Unity 6000.0.35f1 で実行しています。Unity 7 ベータは 7000.0.0b1（Windows）で EditMode テストを確認済みです
- Git クライアント 2.14.0 以降を PATH に通しておいてください。Unity の Package Manager が git URL のパッケージを取得するのに使います（[Unity のマニュアル](https://docs.unity3d.com/Manual/upm-git.html)）。下の VPM リポジトリから入れる場合は要りません
- `com.unity.nuget.newtonsoft-json` 3.2.1。依存として自動で解決されます

## インストール

Unity の Package Manager で **Add package from git URL** を選び、次の URL を入力します。

```
https://github.com/isuzu-shiranui/UnityMCP.git?path=jp.shiranui-isuzu.unity-mcp
```

VCC（VRChat Creator Companion）と ALCOM では、VPM リポジトリ `https://unity-mcp.shiranui-isuzu.dev/vpm.json` を追加してください。どちらもパッケージを zip でダウンロードするので、このフローでは Git は要りません。ワンクリックで追加するリンクと、追加する場所の画面は、導入ガイドの [VCC・ALCOM をお使いの場合](https://unity-mcp.shiranui-isuzu.dev/#vpm-title) にあります。

CLI をインストールします。Windows・macOS・Linux に対応しています。次のどれかを選んでください。

**Windows（PowerShell、`install.ps1`）**

```powershell
irm https://raw.githubusercontent.com/isuzu-shiranui/UnityMCP/main/install.ps1 | iex
```

**macOS / Linux（`install.sh`）**

```bash
curl -fsSL https://raw.githubusercontent.com/isuzu-shiranui/UnityMCP/main/install.sh | sh
```

**Windows（winget）**

```powershell
winget install --id IsuzuShiranui.IsuzuUnityCli
```

winget には、新しいリリースが winget-pkgs の審査を通ってから届きます。リリースの直後は 1 つ前のバージョンが入ることがあります。

**手動（Windows / macOS / Linux）**: [GitHub Releases](https://github.com/isuzu-shiranui/UnityMCP/releases) から OS に合ったバイナリ（`win-x64` / `osx-arm64` / `osx-x64` / `linux-x64`）を直接ダウンロードし、同じリリースの `SHA256SUMS` で検証します。

.NET 10 SDK があれば `dotnet tool install -g IsuzuUnityCli` でも入ります。

続けて、エージェントに CLI の使い方を教えるスキルを入れます。

```bash
isuzu-unity-cli setup                              # Claude Code / Codex 向けのスキル
isuzu-unity-cli setup --mcp --agent cursor         # スキルに対応していないクライアントは MCP で登録
```

Claude Code と Codex は、スキルを読んで CLI で Editor を操作するので、MCP の登録は要りません。登録すると、ツールの定義がリクエストに含まれ、入力トークンが増えます。

- Codex は、提示されたツールの定義をセッションの最初にすべて読み込み、それを以降のリクエストに毎回含めます。6 つの課題を 3 回ずつ解かせた計測では、MCP の登録を外しても全課題を CLI だけで解けて、キャッシュの割引を含めた入力トークンは 47% 減りました。MCP を登録するときは、`setup --mcp --agent codex --group code` で `code` グループ（6 ツール）に絞ってください。それでも登録しない場合より 40% ほど多くかかります。
- Claude Code は定義を必要な分だけ読み込むので、登録の有無による差は 10% ほどです。

`--agent` は `claude-code` / `claude-desktop` / `codex` / `cursor` / `gemini` / `vscode` から選べます。Claude Code はサーバーを Unity プロジェクトのパスの下に登録するので、Claude Code を Unity プロジェクトのフォルダーで起動してください。Editor の Preferences > Unity MCP ページからも登録できます。

クライアントごとの設定、Claude Desktop 向けの拡張機能バンドルと stdio ブリッジは [MCP クライアントの接続](docs/mcp-clients.md) にあります。

### 更新

```bash
isuzu-unity-cli update
```

CLI、開いている Editor のパッケージ、エージェント用のスキルを、まとめて最新のリリースに揃えます。winget や `dotnet tool` で入れた CLI は、それぞれの更新コマンドで上げてから `update` を実行してください。Claude Desktop の拡張機能は自動では更新されません。古いものが入っていると `update` がダウンロード先を示すので、新しい `isuzu-unity-cli.mcpb` を開いて入れ直してください。バージョンごとの注意は [更新の手順](docs/updating.md) にあります。

## 最初のコマンド

Editor がプロジェクトを開くとサーバーが起動し、descriptor ファイルを公開します。CLI はそれを読むので、ポートやトークンの指定は要りません。

```bash
isuzu-unity-cli projects                  # 起動中の Editor 一覧
isuzu-unity-cli tools                     # 利用可能なツール
isuzu-unity-cli call play_mode_status     # ツールの実行
isuzu-unity-cli verify                    # 再コンパイル → エラー抽出 → コンソールのエラー
```

`verify` は、スクリプトを編集したあとの再コンパイルとエラー収集を 1 回のコールにまとめます。`--test` を付けるとテストも実行します。

Editor が複数起動しているときは `--project <name>` で選びます。プロジェクトのディレクトリ内で実行していれば、自動で選ばれます。全コマンドは [CLI リファレンス](docs/cli.md) にあります。

## 描画診断 — スクリーンショットでなく数値で

見た目の問題を、スクリーンショットを眺めて推測するのではなく、Editor が実際に使っている値と数値で調べられます。

- **実効値を読む**: `render_pipeline_info` は実効の描画パイプライン・色空間・Graphics API・品質レベルを返し、Quality 側のパイプライン上書きも報告します。`render_camera_info` は view / projection / GPU projection 行列、`shader_info` はパス数・プロパティ・キーワード空間・render queue、`material_read` は現在値・有効なキーワード・render queue を返します。`shader_errors` はシェーダーのコンパイルエラーを集めます。
- **GPU の中身を統計で見る**: `gpu_readback` はバッファやテクスチャを読み戻し、`min` / `max` / `mean` / `zeroCount` とヒストグラムを返します。`render_capture_buffer` は depth / normals / motion / opaque を画像として保存し、depth では最も近い距離と遠い距離も返します。
- **変更の効果を差分で見る**: `render_compare` は 2 枚のキャプチャの違いを、変化したピクセル数・平均 / 最大デルタ・バウンディングボックス・グリッドで返します。`render_capture_ab` はオブジェクトを隠して撮り直し、その差分を返します。
- **コストを測る**: `render_stats` は draw call・SetPass・三角形・頂点・影を落とすオブジェクトの数・バッチングの効果を、`render_profile_frame` はフレーム時間とアロケーションの内訳を返します。`shader_batching_check` は SRP Batcher を止めている要因を挙げます。

各ツールの引数と注意点は [ツール一覧](docs/tools.md) の「描画・シェーダーのデバッグ」にあります。

## ツール

[ツール一覧](docs/tools.md) には 114 件のツールがあります。この数には、Timeline / Recorder / Test Framework のパッケージがあるときだけ現れる条件付きのツールを含みます。

診断（コンソール、`Editor.log`、コンパイル状態、テスト、シーンヒエラルキー、アセットの読み取り）、オーサリング（GameObject・コンポーネント・アセット・シーン・Prefab・Animator Controller の作成と変更）、描画、Timeline / Recorder、ビルド、C# スニペットの実行、Editor への入力シミュレーションがあります。オーサリングのツールは、コール 1 回が Undo 1 操作にまとまります。

Timeline のツールは `com.unity.timeline` があるときだけ、Recorder のツールは `com.unity.recorder` と `com.unity.timeline` の両方があるときだけ、`test_run` と `test_results` は `com.unity.test-framework` があるときだけ現れます。

一覧と注意点は [ツール一覧](docs/tools.md) にあります。MCP の URL に `?group=diagnostics,authoring` のようにグループを付けると、`tools/list` がそのグループだけを返します。クライアントはツールの説明文を毎回のリクエストで受け取ります。その量は下の[実測値](#実測値)にあります（[MCP クライアントの接続](docs/mcp-clients.md)）。

## 実測値

2026-12-18 に、同じマシンで同じ日に計測した値です。環境が違えば値も変わります。

| 項目 | 値 | 補足 |
|---|---|---|
| CLI の起動（`isuzu-unity-cli --version`） | p50 14.8 ms | Editor には接続しません |
| MCP の `tools/list`（接続を維持した状態） | p50 0.51 ms | 下記の条件の Editor に対して計測 |
| `tools/list` が返した全ツールの定義（112 件） | 31,994 トークン（約 32,000） | `?group=` で絞り込まない場合 |
| ツール名だけの一覧（引数なしの `isuzu-unity-cli tools`） | 357 トークン | |

測定条件:

- Windows 11 Pro / Core i9-14900KF
- isuzu-unity-cli 4.4.2、MCP サーバー（Editor に埋め込まれたパッケージ）4.4.1
- `tools/list` の計測時は Unity Editor 6000.7.1f1 が起動済みでした。実プロジェクトを開いており、シーン内のオブジェクトは 3,468 個です。別の Editor ももう 1 つ同時に起動していました。CLI の起動は Editor を必要としませんが、同じ日に同じマシンで計測しています。
- 時間は、ウォームアップ 3 回のあとに 30 回計測した p50（中央値）です。
- トークン数は、API に渡す形式の JSON を tiktoken の `o200k_base` で数えた値です。ほかのトークナイザーで数えると値は変わります。
- ツールの件数 112 件は、この環境で `tools/list` が返した件数です。入っているパッケージなどによって変わります。

全ツールの定義は約 32,000 トークンあり、軽い量ではありません。クライアントはこれを毎回のリクエストで受け取ります。実際に払う量は、MCP の URL に `?group=` を付けて必要なグループだけに絞るか、名前だけの一覧（357 トークン）から必要なツールを探し、`isuzu-unity-cli tools <名前>` でそのツールの定義だけを見ることで減らせます。

## ツールの追加

Editor 側にメソッドを 1 つ書くだけです。

```csharp
using System.Linq;
using UnityMCP.Editor.Core;
using UnityMCP.Editor.Core.Attributes;

internal static class MyTools
{
    [McpTool(
        "asset_find_by_type",
        "Find project assets of a given type. Prefer a narrow type and a small limit.",
        Idempotency = McpIdempotency.Safe)]
    public static string[] FindByType(
        [McpArg("type", "Unity type name, e.g. Material.")] string type,
        [McpArg("limit", "Maximum paths to return.")] int limit = 50)
    {
        return UnityEditor.AssetDatabase.FindAssets($"t:{type}")
            .Take(limit)
            .Select(UnityEditor.AssetDatabase.GUIDToAssetPath)
            .ToArray();
    }
}
```

これだけで MCP クライアントと CLI の両方から呼び出せます。JSON Schema はシグネチャから生成されます。`[McpTool]` に指定できるプロパティは [アーキテクチャ](docs/architecture.md) にあります。

C# を書かずに、JSON ファイルでツールを追加することもできます。[定義ツール](docs/defined-tools.md) を参照してください。

## ドキュメント

- [ツール一覧](docs/tools.md): ツールの表と注意点
- [MCP クライアントの接続](docs/mcp-clients.md): クライアントごとの設定、Claude Desktop ブリッジ、プロトコルの性質
- [CLI リファレンス](docs/cli.md): 全コマンド、プロジェクトの選択、終了コード、マシン上に置くもの
- [定義ツール](docs/defined-tools.md): JSON ファイルで `probe` / `script` / `sequence` ツールを追加する
- [Editor 入力シミュレーション・記録・再生](docs/input-tools.md): `input_pointer` / `input_key` / `input_record` / `input_replay`
- [アーキテクチャ](docs/architecture.md): アーキテクチャ図、Editor 側のクラス、設定、テスト
- [トラブルシューティング](docs/troubleshooting.md)
- [セキュリティ](docs/security.md)
- [コード署名ポリシー](docs/code-signing-policy.md)：Windows バージョンの署名、担当者、プライバシー
- [更新の手順](docs/updating.md): バージョンごとの上げ方と、途中のバージョンで変わったもの
- [Unity 公式との比較](docs/benchmark.md): 同じ作業を Codex と Claude Code に解かせたときのトークン・時間・完了数
- [v3 からの移行](docs/migration-v3.md)
- [CHANGELOG](jp.shiranui-isuzu.unity-mcp/CHANGELOG.md)

## セキュリティ

サーバーは `127.0.0.1` にだけバインドします。`OPTIONS` を除く全リクエストに bearer token が必要です。descriptor ファイルとトークンファイルはクレデンシャルとして扱ってください。これらを読めるものは、Editor 内でコードを実行できます。プレイヤービルドには、Development Build を含めて一切含まれません。詳細は [セキュリティ](docs/security.md) にあります。

## ライセンス

MIT
