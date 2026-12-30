# CLI リファレンス

`isuzu-unity-cli` の全コマンドと、プロジェクトの選択規則、終了コード、マシン上に置くファイルを説明します。[README に戻る](../README.md)

CLI は Editor が公開する descriptor ファイルを読みます。そのため、ポートの探索やトークンの取り扱いは不要です。

## コマンド一覧

```bash
isuzu-unity-cli projects                 # 起動中の Editor 一覧
isuzu-unity-cli health                   # サーバーの状態・キュー深さ・実行中ジョブ数
isuzu-unity-cli tools                    # ツール名をグループごとに一覧
isuzu-unity-cli tools <tool> [<tool>...] # 指定したツールの説明と引数
isuzu-unity-cli tools --search <words>   # 名前・説明・引数名からツールを探す
isuzu-unity-cli tools --group <name>     # グループで絞り込み（カンマ区切りで複数可）
isuzu-unity-cli call <tool> [...]        # ツールの実行
isuzu-unity-cli verify [...]             # 再コンパイル・テスト・結果の要約を 1 回で
isuzu-unity-cli jobs [id]                # ジョブの一覧、または指定 ID の状態
isuzu-unity-cli jobs <id> --wait         # 終わるまで待って、最後の結果だけを表示
isuzu-unity-cli open [<フォルダー>]        # プロジェクトを Unity で開き、使えるようになるまで待つ
isuzu-unity-cli close [<フォルダー>]       # そのプロジェクトの Unity を終了し、終わるまで待つ
isuzu-unity-cli wait [--timeout <秒>]    # Editor が呼び出しに応じられるようになるまで待つ
isuzu-unity-cli gpu [--wait]             # GPU の使用率・メモリ・使っているプロセスの表示、空くまで待つ
isuzu-unity-cli profile-diff <前> <後>    # 2 回の計測を比べ、差の大きい順に並べる
isuzu-unity-cli test-results <XML>...    # -runTests の結果の XML から、失敗したテストと理由を表示
isuzu-unity-cli setup [--mcp] [...]      # スキルの導入と MCP エンドポイントの登録
isuzu-unity-cli doctor [--fix]           # 何がどこに入っているかの診断と修復
isuzu-unity-cli update [--dry-run]       # CLI とパッケージを揃えて更新
isuzu-unity-cli upgrade [--release vX]   # CLI の更新
isuzu-unity-cli uninstall [--yes]        # 消す対象の一覧表示と削除
isuzu-unity-cli mcp-stdio --project <n>  # Claude Desktop 向け stdio ブリッジ
isuzu-unity-cli mcp-stdio --group <g>    # クライアントに渡すツールをグループで絞る
isuzu-unity-cli mcp-stdio --exclude <t>  # 名前を挙げたツールを外す（* が使える）
isuzu-unity-cli mcp-stdio --read-only    # 何も変更しないツールだけにする
```

## call

```bash
isuzu-unity-cli call play_mode_status
isuzu-unity-cli call console_read_logs --type error --limit 20
isuzu-unity-cli call scene_browse_hierarchy --json '{"name":"Player","limit":5}'
isuzu-unity-cli call execute_code --file snippet.cs
isuzu-unity-cli call play_mode_status --project MyGame
isuzu-unity-cli call play_mode_status --raw          # 結果だけでなくレスポンス全体を表示
```

値の型は自動で決まります。`--limit 20` は数値として送られます。`--active_only true` は真偽値として送られます。同じオプションを 2 回以上書くと配列になります（`--paths one --paths two`）。引用符が通らないシェルで配列を渡すのはこの書き方です。

オブジェクト型の引数は、次のどれかで渡します。

- `--values.speed 45` は `{"values":{"speed":45}}` として送られます。区切るのは最初の `.` だけなので、`--values.m_LocalPosition.x 2` のキーは `m_LocalPosition.x` です。
- `--args-file args.json` は、ファイルに書いた JSON オブジェクトを引数として読みます。BOM 付きでも読めます。コマンドラインのオプションはファイルの同名のキーより優先されます。
- `--position '{x:1,y:0,z:2}'` のように、値が数値だけの JSON は、二重引用符が消えていても元の形に戻して送ります。Windows PowerShell 5.1 はネイティブバイナリに渡す引数から二重引用符を取り除くためです。値に語を含むもの（`{m_Text:true}` など）は、文字列だったか真偽値だったかを区別できないので拒否します。

ツール名の後ろに `--name value` の形になっていない語が残ったときは、捨てずに終了コード 2 で止まります。

`call` は、呼び出した処理が終わってから戻ります。

- `play_mode_play` と `play_mode_stop` は、Play モードの切り替えが終わるまで `play_mode_status` を問い合わせ、その状態を表示します。途中のドメインリロードも待ちます。Editor が Play モードに入らなかったとき（コンパイルエラーなど）は `error [play_refused]` と理由を出して終了コード 1 を返します。
- job ID が返ったときは、そのジョブの終わりまで待って結果を表示します。
- `asset_refresh` でスクリプトの再コンパイルが始まったときは、コンパイルとドメインリロードの終わりまで待ちます。コンパイルエラーがあれば `error [compile_failed]` を出して終了コード 1 を返します。
- 待ちの上限は `--wait-timeout <秒>` で変えられます。既定は Play モードの切り替えが 60 秒、ジョブが 120 秒、コンパイルが 300 秒です。上限に達しても処理は Editor の中で続いていて、終了コード 4 を返します。
- `--no-wait` を付けると、最初のレスポンスをそのまま表示して戻ります。

JSON は端末では整形して出力し、パイプやリダイレクトのときは詰めて出力します。端末でも詰めたいときは `--compact` を付けてください。

`render_compare` と、`save_path` を指定した `render_sheet` は、Editor に送らず CLI の中で処理します。画像ファイルを読み書きするだけなので、Editor がコンパイル中でも閉じていても実行できます。返る数値と画像の中身は MCP から呼んだときと同じです。ただし、相対パスはプロジェクトのフォルダーを基準に解決するため、そのプロジェクトを開いている Editor が必要です。8 ビット RGB / RGBA の PNG 以外の画像（JPG など）も、Editor が処理します。

C# のスニペットは `--file` で渡してください。シェルと JSON エンコーダの両方に通すと、文字列リテラル中のバックスラッシュが失われます。その結果、呼び出し側からは見えない生成ソースでコンパイルエラーが起きます。`--file` はスニペットを base64 で送るので、どちらも経由しません。

`execute_code` に `--bare` を付けると、スニペットの返り値だけを標準出力に表示します。文字列は引用符とエスケープなしで、それ以外は JSON で出します。ログ（`output`）や `unsavedScenes` など、返り値以外の項目は標準エラーに出します。失敗したときは標準出力に何も出さず、終了コード 1 を返します。

```bash
count=$(isuzu-unity-cli call execute_code --bare --file count.cs)
```

Bash で結果をパイプに渡すと、終了コードはパイプの最後のコマンドのものになります。CLI の失敗を見落とさないように、`set -o pipefail` を付けるか、上のように変数で受けてください。

## プロジェクトの選択

プロジェクト内で実行していれば `--project` は不要です。Editor が複数起動していても同じです。カレントディレクトリがどれか 1 つのプロジェクト配下にあれば、そのプロジェクトが選ばれます。

```bash
cd "/work/UnityProjects/MyGame/Assets/Scripts"
isuzu-unity-cli call play_mode_status
# このディレクトリが属する MyGame の Editor に送られます
```

`isuzu-unity-cli projects` の `containsWorkingDirectory` は、カレントディレクトリから選ばれる Editor を示します。

どのプロジェクトにも属さない場所から実行すると、起動中の Editor が 1 つならそれを選びます。複数あるときは推測せず、候補を表示して停止します（終了コード 3）。

Unity プロジェクトのフォルダーの中から実行したのに、そのプロジェクトを開いている Editor が無いときも停止します（終了コード 3）。ほかに開いている Editor には送りません。そのプロジェクトを開くか、`--project` で別のプロジェクトを指定してください。

`--project` は次の順に探します。

1. 製品名（Player Settings の Product Name）の完全一致。大文字と小文字は区別しません。
2. フォルダー名（Editor のタイトルバーに出る名前）の完全一致。大文字と小文字は区別しません。
3. 製品名かフォルダー名の部分一致。候補が 1 つに絞れるときだけ選びます。`mcp-stdio`、`setup --mcp`、`update --project` はこの段を使いません。選んだプロジェクトに接続を固定したり、そのプロジェクトのファイルを書き換えたりするためです。

`/` か `\` を含む値と、`.`、`..` はパスとして扱います。相対パスは作業ディレクトリを基準に解決し、そのパスのプロジェクトだけを選びます。名前との一致は試しません。パスは大文字と小文字を区別して比べます。Windows のドライブ文字だけは区別しません。

一度選択すると、`verify`、`jobs --wait`、`mcp-stdio` は同じプロジェクトパスにだけ再接続します。ポート、トークン、製品名の変更には追従しますが、別のプロジェクトへ自動的に切り替わることはありません。同じパスの descriptor が複数あるときは、それぞれのトークンで `/health` に問い合わせ、応答した 1 つを使います。応答が 1 つに決まらないときと、そのパスを開いている Editor が無いときは、理由と切り替え方を表示して停止します。別のプロジェクトを使うには、コマンドを新しく実行してください。`mcp-stdio` の場合は MCP サーバーを再起動します。

`mcp-stdio` は Editor を開く前に起動でき、最初にプロジェクトを選択した時点でエンドポイントを固定します。絶対プロジェクトパスを持たない descriptor も初回の接続には使えますが、接続失敗後に安全に再検出することはできません。

次のときは、同じプロジェクトでも再接続を断ります。いずれもパスの書き方が変わるためです。

- ジャンクション、`subst`、8.3 形式の短い名前など、別の書き方のパスで開き直したとき
- ドライブ文字以外の大文字と小文字を変えて開き直したとき
- プロジェクトを移動またはコピーしたとき

## 終了コード

| コード | 意味 |
|---|---|
| 0 | 成功 |
| 1 | エラー（`verify` ではコンパイルエラー、テスト失敗、または判定不能のテスト） |
| 2 | 引数の誤り。そのコマンドが持たないオプション、値の無いオプション、`call` にツール名が無い場合に返ります。`verify` の `--timeout` に正の数でない値、`--logs` に 0 以上の整数でない値を渡した場合も同じです |
| 3 | Editor が見つからない、候補が複数あって決められない、選んだプロジェクトに再接続できない、または Editor がトークンを拒否し続けた |
| 4 | `verify`、`jobs --wait`、`wait` の `--timeout` 超過、`call` の `--wait-timeout` 超過。目に見える原因はなく、処理は続いています |
| 5 | 待ちが尽きた時点で、Editor がダイアログの答えを待っている。stderr に `error [awaiting_dialog]` と題名・ボタンが出ます。もう一度待っても終わりません。`editor_dialog_press` で答えてください |
| 6 | 待ちが尽きた時点で、Editor がコンパイル中、インポート中、または別の呼び出しの中にいる。stderr に `error [editor_busy]` が出ます。もう一度待てば進みます |
| 130 | Ctrl+C による中断 |

エラーは stderr に出力されます。そのため、そのままスクリプトに組み込めます。

4.4.2 までは、待ちが尽きると理由にかかわらず 4 を返していました。4 だけを見ているスクリプトは、5 と 6 も待ちの超過として扱ってください。5 と 6 の区別は Editor の `/health` から読みます。ダイアログの検出は Windows 限定なので、他の OS ではダイアログで止まっていても 6 か 4 になります。

## verify

`verify` は、スクリプトを編集したあとの一連の操作を 1 回のコールにまとめます。再コンパイルをリクエストし、ドメインリロードが終わるのを待ちます。そのあとエラーを集め、テストを実行し、結果を要約します。

```bash
isuzu-unity-cli verify                       # 再コンパイル → エラー抽出 → コンソールのエラー
isuzu-unity-cli verify --test                # 加えて EditMode テストを実行して失敗を列挙
isuzu-unity-cli verify --test --filter Foo   # テストを正規表現で絞る（--assembly / --category も可）
isuzu-unity-cli verify --no-compile --test   # コンパイルを飛ばしてテストだけ
isuzu-unity-cli verify --raw                 # 要約を JSON で
isuzu-unity-cli verify --test --raw > before.json     # 今の失敗を保存
isuzu-unity-cli verify --test --baseline before.json  # 新しい失敗だけで成否を決める
```

コンパイル中は Editor のサーバーが一度停止します。`verify` はその間の接続エラーを想定して待ちます。そのあと descriptor を読み直してから続けます。`--timeout` の既定は 300 秒です。

コンパイルエラーは、最初の 5 件について該当行と前後 1 行のソースも表示します。

`--test` では、完了した実行に失敗または判定不能（inconclusive）のテストがあれば終了コード 1 を返します。テストが 1 件も一致しなかったときは `tests: none matched` と表示して終了コード 1 を返します。フィルターの書き間違いを成功と取り違えないためです。スキップだけでは失敗になりません。Editor が返す詳細を制限していても、件数は実行全体の集計です。`--raw` の出力では、`tests.ranAny` がテストを 1 件でも実行したか、`tests.inconclusive` が判定不能の件数、`tests.truncated` が詳細の一部省略を示します。`tests.failures` には、Editor が返した詳細のうち、成功でもスキップでもないものだけが含まれます。

`--baseline <ファイル>` に以前の `verify --test --raw` の出力を渡すと、そのとき失敗していたテストは成否に含めません。表示する失敗は新しいものだけになり、以前からの失敗は件数で示します。以前は失敗していて今回の失敗にないテストは、合格したもの（`fixed`）と、フィルターなどで実行されなかったかスキップされたもの（`did NOT run now`）に分けて挙げます。後者は直ったとは限りませんが、終了コードには影響しません。テストは完全名で照合します。Editor が名前を返す失敗は 200 件までなので、それを超えた実行は終了コード 1 になります。`--raw` では `tests.baseline` に `new`、`known`、`fixed`、`notRun`、`unnamed` が入ります。

トークンが拒否されたときも descriptor を読み直します。トークンが変わっていなければ 15 秒のあいだ読み直しを続け、それでも拒否されれば終了コード 3 で停止します。`--raw` のときは、それまでに実行した手順の要約を `ok: false` として出力します。

コンソールのエラー件数は表示します。ただし古いエラーが残っていることがあるので、成否には含めません。

## jobs

`syncWaitMs`（既定 3 秒）を超えた処理は job ID を返します。

```json
{"state":"running","jobId":"execute_code-3","poll":"/jobs/execute_code-3"}
```

`isuzu-unity-cli jobs` はジョブの一覧を表示します。`isuzu-unity-cli jobs <id>` は指定した ID の状態と結果を表示します。

`call` は既定でジョブの終わりまで待ちます。`--no-wait` を付けたときや待ちの上限に達したときに job ID が返ったら、同じコールをやり直さないでください。処理はまだ動いています。やり直すと 2 回実行されます。

`--wait` を付けると、終わるまで一定間隔で問い合わせて、最後の答えだけを表示します。待っている間に Editor を止めているもの（コンパイル中、ダイアログが出ている、メインスレッドが戻ってこない）は標準エラーへ出します。終了コードは、ジョブが完了したとき 0、失敗または取り消しのとき 1、オプションの誤りで 2、Editor が見つからないか複数あって決められないとき 3、待ちを打ち切ったとき 4 です。

`--timeout <秒>`（既定 300）で待ちを打ち切ります。打ち切ってもジョブ自体は Editor の中で動き続けます。

## open

`open` は、プロジェクトを Unity で開き、呼び出しに応答できる状態になるまで待ちます。フォルダーを省略すると、カレントディレクトリを含むプロジェクトを開きます。

```bash
isuzu-unity-cli open "/work/UnityProjects/MyGame"
```

起動するのは `ProjectSettings/ProjectVersion.txt` に書かれたバージョンの Unity だけです。別のバージョンで開くとプロジェクトが変換されるので、そのバージョンがインストールされていなければ、インストール済みのバージョンの一覧を表示して終了します。Unity は、Unity Hub の既定のインストール先、Hub で変更したインストール先、Hub に手動で追加した場所から探します。

すでに開いている Editor があれば、起動せずにその Editor を待ちます。パッケージが入っていないプロジェクトは、開いても応答しないので起動しません。

`--timeout` の既定は 600 秒です。時間切れになっても Unity は開いたままです。終了コードは `wait` と同じです。ほかに、準備ができる前に Unity が終了したときは 1、必要なバージョンが入っていないときは 3 を返します。

Unity が前回異常終了していると、未保存のシーンのバックアップが `Temp/__Backupscenes` に残ります。そのまま起動すると、残すかどうかを尋ねる画面で止まり、サーバーも始まりません。ヘッドレスでは、確認なしで削除されます。`open` は起動の前にバックアップを `Logs/SceneBackups/<日時>` へ移し、場所を表示します。開くときは、拡張子を `.unity` に変えて `Assets` にコピーしてください。

Unity 自身の起動引数は、`--` の後に書くとそのまま渡されます。

```bash
isuzu-unity-cli open "/work/UnityProjects/MyGame" -- -desiredWorkerCount 2
```

`open` の動作と競合する `-projectPath`、`-createProject`、`-batchmode`、`-quit` と、`--headless` を付けたときの `-logFile` は受け付けません。すでに開いている Editor には、これらの引数は適用されません。

### ヘッドレスで開く

`--headless` を付けると、ウィンドウを表示せずにプロジェクトを開きます。画面を使わない自動処理や、ほかの作業の裏での確認に向いています。

```bash
isuzu-unity-cli open "/work/UnityProjects/MyGame" --headless
isuzu-unity-cli close "/work/UnityProjects/MyGame"
```

ウィンドウがないため、Scene ビューやエディターのパネルは撮影できません。Game ビューは撮影でき、`position` と `look_at` で視点も変えられます。ダイアログは表示されず、Unity が既定の選択で処理を続行します。Play モードは約 60 FPS で進みます。

ウィンドウがないとき、Unity は既定で描画スレッドを使わず、描画の処理もメインスレッドで行います。ウィンドウを開いた Editor に近い条件で処理時間を測るには、`-force-gfx-mt` を付けて起動します。Graphics Jobs を使うプロジェクトでは、代わりに `-force-gfx-jobs split` か `-force-gfx-jobs native` を付けます。

```bash
isuzu-unity-cli open "/work/UnityProjects/MyGame" --headless -- -force-gfx-mt -releaseCodeOptimization
```

- スクリプトにコンパイルエラーがある場合、Unity はヘッドレスでは起動しません。`open` はエラー内容を表示し、終了コード 1 を返します。
- ログはプロジェクト内の `Logs/isuzu-unity-cli-headless.log` に出力されます。
- パッケージは 4.6.0 以降が必要です。それより古いバージョンでは起動しても応答しないため、起動前に中断します。
- 明示的に閉じるまで起動したままになります。使い終わったら `close` で終了してください。

## close

`close` は、プロジェクトを開いている Unity を終了し、プロセスが完全に終了するまで待機します。ヘッドレス起動・通常のウィンドウ起動のどちらでも使えます。

シーン・Prefab・ウィンドウに未保存の変更があるときや、Play モード中・テスト実行中は、理由を表示して終了を拒否します。`--discard` を付けると、未保存の変更を破棄して終了します。変更のあるアセットは終了時に Unity が保存します。

閉じる対象は、引数のフォルダー、`--project` で指定したプロジェクト、またはカレントディレクトリが属するプロジェクトの Unity のみです。対象が特定できない場合、起動中の Editor が 1 つだけでも自動的には閉じません。

`--timeout` の既定値は 120 秒です。タイムアウトしても Unity を強制終了しません。終了コードは次のとおりです。

- `0`: Unity が終了した
- `1`: 終了を拒否された
- `2`: オプションの誤り、または対象プロジェクトを特定できない
- `3`: 対象プロジェクトを開いている Editor がない
- `4`: タイムアウト時間内に終了しなかった
- `5`: ダイアログが応答待ちのため、終了要求を送らなかった
- `6`: コンパイル中などのため、終了要求を送らなかった

## wait

`wait` は、Editor が呼び出しに応じられる状態になるまで待ちます。Unity を起動した直後や、スクリプトを書き換えた直後に、次の呼び出しの前に置きます。

```bash
isuzu-unity-cli wait                 # 既定は 300 秒まで
isuzu-unity-cli wait --timeout 600   # 初回のインポートが長いプロジェクト
```

待つ対象は 4 つです。Editor がまだ開いていない、ドメインリロード中でサーバーが止まっている、コンパイル中かインポート中、メインスレッドがダイアログなどで止まっている、のどれかである間は戻りません。準備ができると `{"ready":true,"project":...,"unity":...,"waitedSec":...}` を表示して 0 を返します。`--raw` は代わりに `/health` の内容を表示します。

ダイアログは、見つけた時点で題名とボタンを stderr に出します。時間切れを待たずに答えられるようにするためです。答えれば、そのまま待ちが続いて 0 で終わります。

終了コードは、準備ができたとき 0、オプションの誤りで 2、Editor が現れなかったとき 3、時間内に準備ができなかったとき 4、ダイアログが答えを待っているとき 5、コンパイル中・インポート中・別の呼び出しの中のとき 6 です。Editor が複数起動していて選べないときは、待たずに 3 で止まります。待っても解決しないためです。

## gpu

`gpu` は、グラフィックスカードごとの使用率、専用メモリと共有メモリ、使っているプロセスと、PC 全体のコミットの空きを表示します。Editor を開いていなくても使えます。Windows 専用です。

```bash
isuzu-unity-cli gpu                              # 今の状態
isuzu-unity-cli gpu --wait                       # 使用率が 20% を下回るまで待つ
isuzu-unity-cli gpu --wait --free-memory 4000    # 専用メモリが 4,000 MB 以上空くのも待つ
isuzu-unity-cli gpu --wait --free-commit 60000   # PC のコミットが 60,000 MB 以上空くのも待つ
```

計測や撮影の前に `--wait` を置くと、ゲームやほかの計測が終わるまで待てます。1 秒おきに調べ、条件を 5 回続けて満たすと 0 で終わります。

- `--below <パーセント>`: この使用率を下回れば空いているとみなします。既定は 20 です。
- `--free-memory <MB>`: 専用メモリの空きも条件に加えます。
- `--free-commit <MB>`: PC 全体のコミットの空きも条件に加えます。大きなプロジェクトをもう 1 つ開く前に、その Editor が使う量に余裕を足して指定します。すでに動いている Editor がこの後に使う量は含まれません。
- `--adapter <名前>`: 名前にこの文字列を含むカードだけを対象にします。指定しなければ、すべてのカードが空くまで待ちます。
- `--timeout <秒>`: 待つ上限です。既定は 300 秒です。

使用率は、タスクマネージャーと同じく、最も使われているエンジンの値です。`processes` には、使用率が 1% 以上か専用メモリが 100 MB 以上のプロセスを、使用率の高い順に 8 件まで並べます。

終了コードは、表示できたか空いたとき 0、カウンターを読めないとき 1、オプションの誤りで 2、時間内に空かなかったとき 4 です。4 のときは、空いていなかった理由を stderr に出します。

## profile-diff

`profile-diff` は、2 回の計測を比べて、差の大きい順に並べます。Editor は要りません。

```bash
isuzu-unity-cli profile-diff Logs/before.json Logs/after.json
isuzu-unity-cli profile-diff Logs/before.json Logs/after.json --by total --top 50
isuzu-unity-cli profile-diff before-1.json after-1.json --before before-2.json --after after-2.json
```

渡すファイルは、[`McpSnippet.Measure`](async-snippets.md) が保存したものです。自作の計測の結果も、`{"名前": [1 周目のミリ秒, 2 周目, 3 周目]}` の形にすれば渡せます。

- `deltaMs`: 周の中央値どうしの差です。後のほうが速ければ負になります。
- `noiseMs`: 同じファイルの中での周ごとの幅（最大と最小の差）です。前と後の大きいほうを使います。
- `withinNoise`: 差が `noiseMs` 以下なら true です。変更の効果とは言えません。
- `frameMsWithoutFileClosing`: Editor がファイルを閉じる時間を除いたフレーム時間です。前と後の両方のファイルにあるときに出します。
- `mainThread`: [メインスレッドが 1 フレームを何に使ったか](async-snippets.md)の内訳の差です。GPU の marker が軽くなってもフレームが縮まないときは、ここで理由が分かります。
- `host`: [計測中の PC の状態](async-snippets.md)です。決まった計算の時間が 10% を超えて違うときと、ほかのプログラムが使ったコア数が 1 を超えて違うときは、`notes` に注意を出します。GPU メモリの 99% を超えて使っていた周があるときも同じです。
- `loggedErrors`: 計測中にエラーか例外が出た側があれば、件数とメッセージを `notes` に出します。例外で止まった処理の分だけ、速く見えるためです。
- パッケージの版: 前と後で違うパッケージを `notes` に出します。同じプロジェクトで版を切り替えると、`Library/BurstCache` に残ったもう一方の版の機械語が使われることがあります。切り替えたときに `BurstCache` を消してから測ってください。
- `calls`: 1 フレームあたりの呼び出し回数と、その差です。

Unity を起動し直すと、同じ条件でも時間が変わります。1 回の起動の中の周だけでは、この差が `noiseMs` に入りません。前と後を別々の起動で測るときは、それぞれ 2 回以上起動して測り、2 つ目からのファイルを `--before` と `--after` で渡します（何度でも指定できます）。同じ側のファイルの周は、すべて 1 つの計測としてまとめて比べます。片方の側が 1 回の起動だけのときは、`notes` で知らせます。

`--by total` は、marker が呼び出した処理も含む時間で比べます。既定は、含まない時間（`self`）です。`--top` は表示する件数で、既定は 20 です。C# の最適化の設定やフレーム数が前と後で違うときは、`notes` で知らせます。

終了コードは、比べられたとき 0、ファイルかオプションの誤りで 2 です。

## test-results

`test-results` は、Unity の `-runTests` が `-testResults` に書き出した XML を読み、失敗したテストと理由を表示します。Editor は要りません。Editor を開いてテストを実行するときは、`verify --test` を使います。

```bash
isuzu-unity-cli test-results Logs/tests.xml
isuzu-unity-cli test-results "Logs/tests_*.xml" --baseline Logs/before.xml
isuzu-unity-cli test-results Logs/tests.xml --filter 'Shadow.*Moving'
```

ファイルごとの件数に続けて、失敗したテストの名前、メッセージ、スタックトレースの先頭、テストの出力を表示します。引数だけが違い、メッセージが同じ失敗は、1 つにまとめて件数を付けます。10 種類を超えるときは、1 行ずつに縮めます。スキップしたテストは、理由ごとの件数で示します。判定なし（inconclusive）は失敗と分けて表示しますが、終了コードでは `verify` と同じく失敗として扱います。

- `--filter <正規表現>`: 完全な名前が一致するテストだけを、合格したものも含めて表示します。
- `--baseline <XML>`: 以前の結果と比べ、新しい失敗、以前からの失敗、直ったもの（`fixed`）、今回は実行されなかったもの（`did NOT run now`）に分けます。以前からの失敗は 1 行ずつ示し、10 件以下なら理由も付けます。新しい失敗は、以前は合格していたものと、以前はなかったテストを区別します。1 秒以上かかったテストには、以前と今回の所要時間を付けます。何度でも指定できます。
- `--known <ファイル>`: 理由の分かっている失敗を除きます。1 行に正規表現を 1 つ書き、`#` の後に理由を書きます。一覧にあるのに合格したものは、消し忘れとして知らせます。
- `--expect <正規表現>`: 一致するテストが 1 件も合格か失敗の結果を出していなければ、終了コードを 1 にします。何度でも指定できます。
- `--raw`: JSON で表示します。メッセージもスタックトレースも省略しません。

終了コードは、失敗がないとき 0、失敗があるときと 1 件も実行されていないファイルがあるとき 1、ファイルかオプションの誤りで 2 です。`--baseline` の以前からの失敗と、`--known` にある失敗は数えません。`--filter` を付けると、どのファイルにも一致するテストがないときに 1 です。

## tools

`isuzu-unity-cli tools` はツール名だけをグループごとに 1 行で表示します。説明まで含めた一覧はエージェントのシェルツールが 1 回に表示できる量を超え、途中で切れるためです。

- `tools <tool> [<tool>...]` は、指定したツールの説明と、引数ごとの名前・型・既定値・必須かどうか・説明を表示します。
- `tools --search <words>` は、名前・説明・引数名に語を含むツールを、名前に含むものを先にして最大 10 件表示します。
- `tools --long` は、全ツールの引数と説明を 1 ツールずつ表示します。
- `--raw` は、Editor が返すカタログを JSON のまま表示します。ツール名を渡したときは、そのツールの定義だけを表示します。
- `--group <name>[,<name>]` はグループで絞り込みます。グループは `diagnostics` / `authoring` / `rendering` / `timeline` / `build` / `code` / `input` です。

## setup

```bash
isuzu-unity-cli setup                                            # Claude Code / Codex 向けスキルを導入
isuzu-unity-cli setup --mcp --agent claude-code --scope project  # MCP エンドポイントも登録
isuzu-unity-cli setup --agent codex --group code                 # code グループだけで MCP を登録
```

`--mcp` は Editor が起動している必要があります。URL とトークンは Editor の descriptor から読みます。`--group` を付けると、登録する URL に `?group=` が付き、クライアントにはそのグループのツールだけが渡ります（stdio ブリッジで登録するクライアントには `--group` 引数が付きます）。`--group` だけでも MCP を登録します。`doctor --fix` は登録を書き直すときもグループを残します。フラグの詳細は [MCP クライアントの接続](mcp-clients.md) を参照してください。v3 のスキルフォルダーが残っていれば削除します。

`--project` は完全一致とパスだけで探し、部分一致は使いません。見つからないときは、その理由を表示します。

## update

CLI と Unity パッケージは 1 つのバージョンとして公開され、リリースは両者が一致しないと止まります。それでも手元では簡単にずれます。`upgrade` が入れ替えるのは CLI だけで、パッケージの更新は別の場所で行うためです。

```bash
isuzu-unity-cli update --dry-run   # 何が変わるかだけ表示
isuzu-unity-cli update             # CLI と、起動中の Editor のパッケージを揃える
isuzu-unity-cli update --project X # そのプロジェクトのパッケージだけ
isuzu-unity-cli update --release v4.3.1 # CLI とパッケージをそのバージョンに揃える（古いバージョンにも戻せる）
```

パッケージのインストール方法 6 通りのうち 4 通りはここからは更新できません。その場合は、動かす手順を名指しで示します。

| インストール方法 | `update` の動作 |
|---|---|
| `Packages/manifest.json` の git URL | 依存のタグを書き換える |
| レジストリのバージョン指定 | バージョンを書き換える |
| `file:` の作業コピー | 断ります。前に進めるのは git の仕事です |
| `Packages/` 直下の実体 | 断ります。Unity はそちらを読んで manifest を無視するので、manifest を書き換えても何も読まれない行が変わるだけです |
| VCC / ALCOM | 断ります。`vpm-manifest.json` で管理されているので、そちらで更新してください |

書き換えたあと、Unity は Editor にフォーカスが戻った時点で解決します。待たずに反映するには `package_resolve` を呼びます。

CLI を winget か `dotnet tool` で入れた場合、`update` と `upgrade` は CLI を置き換えません。その道具の更新コマンドを表示し、`--release` は受け付けません。CLI を更新するまでは、各プロジェクトのパッケージを CLI と同じバージョンまでしか上げません。すでにそれより新しいバージョンのプロジェクトは、そのままにします。

新しいリリースがあるときは、他のすべてのコマンドが標準エラーに 1 行だけ出します。この行は `doctor` か `update` が最後に調べた結果を読んでいるだけで、ネットワークには触れません。`call` 1 回が約 20 ms で終わるのに対し、GitHub への問い合わせは 5 秒のタイムアウトを持つためです。

## doctor / upgrade / uninstall

```bash
isuzu-unity-cli doctor          # 何がどこに入っているか、古いものが残っていないか
isuzu-unity-cli doctor --fix    # 直せるものは直す（古くなったスキル、ポートが変わった登録など）
isuzu-unity-cli upgrade         # CLI だけを最新バージョンに更新（--release でバージョン指定）
isuzu-unity-cli uninstall       # 消す対象を一覧表示するだけ
isuzu-unity-cli uninstall --yes # 実行
```

`doctor --fix` が直すのは、トークンで起動中の Editor と結び付く登録の URL と、Claude Code の登録のうちプロジェクトのパスで結び付くものです。URL だけが一致してトークンが違う登録は、どのプロジェクトの登録か分からないので書き換えず、`setup --mcp` を案内します。

`uninstall` は MCP クライアント設定から `isuzu-unity` エントリだけを取り除きます。他のサーバーや設定には触れません。

Editor が起動中だと descriptor がすぐ再作成されます。その場合は実行を拒否し、先に Editor を閉じるよう案内します。Unity パッケージ本体の削除は Package Manager から行ってください。

## 所要時間の内訳

`UNITY_MCP_TRACE=1` を設定して実行すると、段階ごとの経過時間を標準エラーへ出力します。経過時間はプロセス開始からのものです。

```
trace runtime-start      14.6 ms
trace main               16.1 ms
trace parsed             16.3 ms
trace resolved           16.7 ms
trace request-built      16.9 ms
trace connected          18.4 ms
trace response           20.2 ms
trace reported           20.4 ms
```

`runtime-start` は、OS が記録したプロセス開始時刻から `Main` に入るまでです。これはバイナリ自身の起動時間にあたります。

`resolved` までが descriptor の読み取りです。`connected` から `response` までが Editor 側の処理時間です。フォーカスの無い Editor では、この区間が長くなります。詳しくは [トラブルシューティング](troubleshooting.md) の `loopWaker` の項を参照してください。

## WSL2 から Windows の Editor へ

Editor は Windows 側の `127.0.0.1` にだけバインドします。descriptor も Windows のプロファイル配下に書きます。そのため、WSL2 側の CLI からは既定では見えません。

`UNITY_MCP_STATE_DIR=/mnt/c/Users/<you>/AppData/Local/UnityMCP` で descriptor の場所を指定してください。あわせて `UNITY_MCP_HOST` に Windows 側のアドレスを指定します。

Windows 側では追加の設定が必要です。`netsh interface portproxy` で該当ポートを転送してください。WSL2 の mirrored networking を有効にする方法でも構いません。この構成は動作保証の対象外です。

## マシン上に置くもの

状態はすべて 1 つのディレクトリ配下にまとまっています。

| パス | 中身 |
|---|---|
| `%LOCALAPPDATA%\UnityMCP\instances\` | 起動中 Editor の descriptor（ポート・MCP URL・トークンの場所など）。Editor 終了時に削除されます。起動時には、プロセスが終了済みのものを削除します |
| `%LOCALAPPDATA%\UnityMCP\tokens\` | プロジェクトごとの bearer token |
| `%LOCALAPPDATA%\UnityMCP\cache\` | ツールカタログのキャッシュ |
| `%LOCALAPPDATA%\UnityMCP\tools\` | [定義ツール](defined-tools.md)の JSON ファイル |
| `%LOCALAPPDATA%\UnityMCP\recordings\` | [入力ツール](input-tools.md)の記録 |
| CLI 本体 | `dotnet tool install` ならグローバルツールの置き場所に置かれます。インストールスクリプトならユーザーごとのバイナリ置き場に置かれます |
| `~/.claude/skills/isuzu-unity-cli/` | Claude Code 向けスキル（`setup` で導入）。`CLAUDE_CONFIG_DIR` を設定していれば、その配下に置かれます |
| `~/.codex/skills/isuzu-unity-cli/` | Codex 向けスキル（`setup` で導入）。`CODEX_HOME` を設定していれば、その配下に置かれます |
| MCP クライアント設定の `isuzu-unity` エントリ | `setup --mcp` で追加されます |

macOS / Linux では `%LOCALAPPDATA%` の位置が `~/.local/share` または `~/Library/Application Support` になります。`isuzu-unity-cli doctor` が実際の場所を表示します。
