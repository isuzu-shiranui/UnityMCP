# ツール一覧

Editor が公開するツールを、グループごとの表で説明します。[README に戻る](../README.md)

利用できるツールは接続している Editor のパッケージ構成で変わります。Timeline と Recorder のツールは、それぞれ`com.unity.timeline`と`com.unity.recorder`があるときだけ現れます。`test_run`と`test_results`には`com.unity.test-framework`が必要です。

冪等性の列は、接続失敗時に自動リトライしてよいかを示します。組込みツールはread-onlyかつ再試行可能なものだけを`safe`としています。任意getterを呼ぶ`reflect_read`/`gpu_readback`と、ファイル出力を行える`capture_screenshot`は`unsafe`です。

Unity 6.5 以降では `instanceId` が JSON の数値ではなく文字列で返ります。64 ビットの EntityId は JSON の数値では正確に表せないためです。引数の `instance_id` は数値と文字列のどちらでも受け付けます。

実際に公開されているツールは `isuzu-unity-cli tools` で確認できます。一覧は Editor から取得するので、接続している Editor のバージョンと必ず一致します。

## 診断（見る）

| ツール | 冪等性 | 用途 |
|---|---|---|
| `console_read_logs` | safe | コンソールのエントリを読む。`total` は絞り込みに一致した件数、`inConsole` はコンソール全体の件数、`errors` / `warnings` は絞り込みに関係なく重大度ごとの件数。**スタックトレースは既定で付きません**（各エントリが `f` と `l` でファイルと行を持っているため）。必要なときは `stack_trace: true` を渡します。例外 20 件で 612 トークン対 1,692 トークンの差です。ファイルのパスは末尾 3 セグメントに短縮します。`type` はカンマ区切りで複数を指定できます（`error,warning`）。大文字小文字は区別しません |
| `console_get_count` | safe | エラー / 警告 / ログの件数 |
| `console_clear` | unsafe | コンソールをクリア |
| `editor_log_tail` | safe | `Editor.log` を直接読む（Editor が固まっていても動く） |
| `editor_dialog_list` | safe | Editor が表示中のモーダルダイアログの題名・本文・ボタンと、メインスレッドの停止時間（Editor が固まっていても動く。Windows 限定） |
| `editor_dialog_press` | unsafe | 表示中のダイアログのボタンを押してメインスレッドを再開する。`confirm: true` が必要。「Don't Save」系は未保存の作業を捨てるので、先に `editor_dialog_list` で本文を読む |
| `package_resolve` | unsafe | Package Manager に `Packages/manifest.json` を読み直させ、変わった分をインストールさせる。Unity は Editor にフォーカスが戻れば自分でこれを行うので、これは「manifest を書き換えた直後に、待たずに反映したい」場合のためのもの。`isuzu-unity-cli update` がプロジェクトを新しいリリースへ動かすときに使う。解決はドメインリロードを起こすため、**先にレスポンスを返してからリロードが走る**。そのとき処理中だったコールは失われる。`confirm: true` が必要。manifest が要求していないものは何もインストールしない |
| `compile_status` | safe | コンパイル中か、直前のコンパイルが成功したか |
| `compile_request` | unsafe | 再コンパイルをリクエスト。先にアセットの完全なリフレッシュが実行されるので、変更されたアセットのインポートが起きます。モーダルダイアログが開くこともあります |
| `test_run` | unsafe | EditMode / PlayMode テストの実行を開始 |
| `test_results` | safe | 実行中・直近のテスト結果（実行中でも読める）。`total` は実行したテストの件数（スキップを除く）、`ranAny` は 1 件でも実行したかどうかです |
| `scene_browse_hierarchy` | safe | シーンヒエラルキーの走査。`path` を返すので編集系にそのまま渡せます。絞り込んでも、一致したオブジェクトへ至る親は結果に含まれます。**一致したものの子は、その子自身が一致しない限り出ません** — 親の名前で絞ると親1つだけが返ります。返らなかった子の数は `childrenNotShown` で分かります。フィルターが落とした場合と、`max_depth` が手前で止まった場合の両方に付くので、このキーが無いノードは葉、あるノードはまだ下があります。`fields` で絞っても落ちません。`missing_scripts: true` は、スクリプトが解決できないコンポーネントを持つオブジェクトだけを返します。各オブジェクトの `missingScripts` が、その件数です。ノードに無いキーは既定値です（active は true、tag は Untagged、layer は Default、欠けたスクリプトなし）。`object_path` を渡すと、シーンのルートではなくそのオブジェクトから下だけを返します。特定のオブジェクトの下に何があるかを訊くのに、シーン全体を取る必要はありません。レスポンスは必ず `snapshotId` を返し、それを `since` に渡すと木の代わりにその状態との差分が返ります。snapshot はスクリプトの再読み込みを越えないので、失効していれば `sinceExpired` を付けて木が返ります。`limit` や `offset` で一部しか返らなかったレスポンスの snapshot は、差分の基準にできません |
| `scene_list` | safe | 開いているシーンとビルド設定のシーン |
| `inspect_read` | safe | シリアライズプロパティの読み取り。`component_type` を省くと GameObject 自身が対象です。配列は長さと要素の指定方法に加えて、中身も `elements` として返します（先頭20件まで。それ以上あるときは `elementsShown` が付きます）。要素が構造体のときは中身を返しません。`component_type` は短い型名でも完全な型名でも受け付けます。省いたときにプロパティが GameObject に無ければ、そのプロパティを持つコンポーネントが 1 つだけならそれを使い、レスポンスの `component` に型名を返します。複数あれば候補を並べて断ります。プロパティパスが見つからないときは、C# の名前（`mass`）を一意に決まる範囲でシリアライズ名（`m_Mass`）として探し、決まらなければ近い名前を並べて断ります。`asset_path` を渡すとアセットを対象にします（下の `inspect_write` を参照） |
| `inspect_list` | safe | シリアライズプロパティの一覧。`component_type` を省くと、その GameObject が持つコンポーネントの一覧になります。`detail: "full"` を付ければ全コンポーネントのプロパティが1回で返るので、コンポーネントごとに呼ぶ必要はありません。`asset_path` を渡すとアセットを対象にします（下の `inspect_write` を参照） |
| `asset_find` | safe | 型 / 名前 / フォルダー / ラベルでアセット検索。レスポンスは `limit` で打ち切ります。一致件数は `total` に入ります |
| `asset_info` | safe | 型・GUID・importer・ラベル。依存は `include_dependencies` を渡したときだけ返します |
| `play_mode_status` | safe | 再生中 / 一時停止中 / コンパイル中。`pending` は、`play_mode_play` か `play_mode_stop` を受け付けてから切り替えが終わるまで `"play"` か `"stop"` を返します。Play への切り替えでは、指定した一時停止の状態になり 1 フレーム進んだところで終わりです。`refused` は、直近のリクエストが受け付けられなかったとき（コンパイルエラーなど）に、そのリクエストと理由を返します。どちらもドメインリロードをまたいで保持します |
| `project_assemblies` | safe | ロード済みアセンブリ一覧 |
| `project_packages` | safe | UPM パッケージ一覧 |
| `capture_screenshot` | unsafe | Game / Scene ビューや Editor パネルの画像。パネルは画面から読み取るので、Editor に重なっているものが一緒に写ります。ウィンドウを手前に出してから撮ります。`save_path` を渡すとファイルに出力します。途中のディレクトリは作成し、既存のファイルは上書きします。`focus` に写したいオブジェクトを渡すと、カメラの視野に入っていないときは撮らずに断ります。`warmup_frames` を渡すと、撮る前にその数の Editor フレームのあいだ毎フレーム 1 回カメラを描画します。Edit モードではビューが再描画されない限りカメラは描画されないので、待つだけでは時間方向のアンチエイリアスや自動露出が収束しません。ただし Edit モードでは `Time.frameCount` が進まないので、フレーム番号を使う処理は Play モードでしか収束しません。`game` と `scene` はカメラを指定した大きさで描画します。ビューと縦横比が違うと視錐台が変わり、カリングやカメラごとの履歴がビューに映るものと違ってきます。`render_at: "view"` を渡すと、ビューと同じ大きさで描画して画像だけを縮小します。`position`、`look_at`（または `rotation`）、`fov` を渡すと、`game` と `scene` をその位置・向き・画角から描画します。カメラは描画のたびに元へ戻すので、呼び出しのキャンセルやドメインリロードが起きても、動いたままにはなりません |
| `job_status` | safe | 長いコールが返した job id の状態と結果。記録は完了から10分で消え、**ドメインリロードを跨ぐと残りません**。そのため「終わった job」と「リロードで中断された job」は区別できず、どちらも見つからないと答えます。自分の仕事がリロードを起こす job（アセットを保存する設定変更・再コンパイル・Play Mode 開始）は必ずこうなるので、job を追わずに、変えたはずのものを読み直して確かめます |
| `job_wait` | safe | job が終わるまで待って結果を返す。`job_status` を繰り返し呼ぶ代わりに使います。`timeout_seconds`（既定 25、最大 50）で待ちを打ち切ると `status` が `running` のまま返り、何が Editor を止めているかを添えます。そのときはもう一度呼んでください。上限が 50 秒なのは、多くの MCP クライアントが 1 回のリクエストを 60 秒で打ち切るためです |
| `job_cancel` | unsafe | まだ始まっていない job を取り消す。メインスレッドで実行中の処理は止められません。そのときは `cancelled: false` と `outcome: already_started` が返り、副作用は起きるものとして扱ってください |
| `animator_inspect` | safe | Animator Controller の読み取り。`layer` を省くと、パラメーターと各レイヤーの 1 行ずつの要約だけを返します。ステートは返しません。レイヤーが 20 あるコントローラーでは、ステートが数百になるためです。`layer` を渡すと、そのレイヤーのステート（モーション、速度、Write Defaults、ノード位置）と、各ステートから出る遷移とその条件、レイヤーの Any State と Entry の遷移を返します。サブステートマシンの中のステートは `マシン名/ステート名` で指します |
| `animator_audit` | safe | Editor が何も知らせてくれない問題を Animator Controller から洗い出す。何も変更しません。報告するのは、どこからも参照されていないパラメーター、モーションが空のステート、既定ステートから到達できないステート、ステートが 1 つも無いレイヤー、名前が重複したレイヤー、条件も Exit Time も無い遷移、そして 1 つのレイヤーの中で Write Defaults が食い違っているステートです |
| `memory_usage` | safe | 読み込まれているオブジェクトの重さを、**プロジェクトの資産かどうかで分けて**大きい順に返す。この切り分けが要点で、Editor は自前のレンダーターゲットやアイコンアトラスを抱えており、それらがメモリ上の最大のテクスチャになることが普通にあります。混ぜて報告しても開発者にできることがありません。種類ごとの合計を先に返し、そのあと重い順に個別のアセットをパスつきで挙げます。**今読み込まれているものの大きさ**であって、ディスク上のファイルサイズでも、ビルドしたプレイヤーが抱える量でもありません。Editor はビルドが持たない形でテクスチャを保持するので、予算ではなく順位として読みます |
| `ui_hit_test` | safe | 画面のある点をクリックしたとき、実際にどの uGUI 要素に届くか。「ボタンを押しても何も起きない」に答えるためのものです。点の下にある要素をイベントシステムが見る順に並べるので、先頭が実際にクリックを受け取るものです。`object_path` に本来押したい要素を渡すと、何がその上に被っているかを名前で答えます。あわせて、点の下にありながら当たり判定に出てこない要素を理由つきで列挙します（Raycast Target が off、オブジェクトが非アクティブ、CanvasGroup の Blocks Raycasts が off、ルートの Canvas に GraphicRaycaster が無い）。**Play モード中でないと使えません。** `EventSystem.current` が動作中にしか設定されないためで、Edit モードではどの点も「何も無い」と答えてしまい、壊れた UI と見分けがつかなくなります。uGUI 専用で、UI Toolkit は対象外です。com.unity.ugui が入っていないプロジェクトでは、このツール自体が現れません |
| `ui_click` | unsafe | Play モード中の uGUI 要素を、EventSystem を通して押します。Editor にフォーカスが無くても届きます。対象は `object_path`、`instance_id`、`text`（表示文字列かオブジェクト名。有効で操作できる Selectable のうち 1 つに決まるもの）、`position`（左下原点の `[x, y]`。`normalized` で 0〜1 の割合）のどれか 1 つです。狙った点の最前面が対象でもその子でもなければ、押さずに何が被っているかを返して断ります。押したあと `wait_frames`（既定 1）フレーム進めてからレスポンスを作り、`textChanges` に変わった Text / TMP_Text を並べます（最大 2,000 コンポーネントを比べ、変化は 50 件まで）。Selectable と、対象か親にあるポインターの down / up / click ハンドラーに届きます。ドラッグとスクロールは送りません。入力デバイスを直接読むコードには届きません |
| `definitions_list` | safe | 定義ツールの一覧と読み込みエラー |

## オーサリング（作る・変える）

1 回のコールが Undo 1 操作にまとまるのは、`UndoGroup` が付いたツールです。オーサリングでは `gameobject_` で始まる 8 つ、`inspect_write`、`prefab_create`、`prefab_instantiate`、`animator_create`、`animation_clip_create`、そして `animator_` で始まる編集用の 10 個の、合わせて 23 個です。描画では `material_set`、`material_create`、`scene_settings` です。ビルドでは `project_settings` です。Timeline と Recorder では `timeline_` で始まる 7 つと `recorder_add_track` です。

それ以外は Undo でまとめて戻せません。`asset_delete` は Undo ではなく OS のゴミ箱へ移動するので、通常はゴミ箱から取り出して戻します。フォルダーを渡すと、配下すべてが移動します。

`prefab_apply` は Prefab アセットを書き換えます。その Prefab の全インスタンスに影響します。戻せないので `confirm: true` を求めます。

`scene_open` / `scene_save` / `scene_create` はシーンファイルの操作で、Undo の対象外です。`menu_execute` が Undo の対象になるかどうかは、実行するメニュー項目の実装しだいです。`play_mode_` で始まる 5 つは Editor の再生状態を変えるもので、Undo とは無関係です。

`animator_` で始まる編集用のツールは Undo で戻せます。ただし影響は、目の前のシーンより広い範囲に及びます。Animator Controller はアセットです。書き込みは、そのコントローラーを使っているすべてのシーン・Prefab・キャラクターに及びます。

`.controller` ファイルは、コールが返る前にディスクへ書かれます。Undo が戻すのはメモリ上のコントローラーだけで、ファイルは戻しません。次に何かが保存するまで、ファイルには Editor がもう表示しない変更が残ります。

| ツール | 冪等性 | 用途 |
|---|---|---|
| `gameobject_create` | unsafe | GameObject / プリミティブの生成。生成したオブジェクトが選択状態になります。プリミティブには Unity と同じく Collider が付きますが、`collider: false` で外した状態で作れます（見せるだけの形に、あとから外すコールを足さずに済みます） |
| `gameobject_delete` | unsafe | 削除（Undo で戻せる） |
| `gameobject_duplicate` | unsafe | 複製。コピーは Prefab とのリンクを持たないただの GameObject なので `prefab_apply` は受け付けません。そのコピーが選択状態になります |
| `gameobject_reparent` | unsafe | 親子付け。ワールド位置は既定で維持します。`keep_world_position: false` ではローカル位置とローカル回転をリセットするので、親の原点に移動します |
| `gameobject_set_transform` | unsafe | 位置 / 回転 / スケール。指定した軸だけ変える |
| `gameobject_set_active` | unsafe | 有効・無効の切り替え |
| `gameobject_add_component` | unsafe | コンポーネント追加。`values` にシリアライズプロパティと値を渡すと、追加と同時に書き込みます。書き込みは `inspect_write` と同じ処理で、追加と同じ 1 つの Undo にまとまります。1 つでも書けなければ、依存して追加されたコンポーネントも含めて追加ごと取り消して断ります。書いた値はレスポンスの `written` に入ります |
| `gameobject_remove_component` | unsafe | コンポーネント削除。基底型でも一致するので、`Renderer` が MeshRenderer に当たります。同じ型が複数あるときは `index` で選びます |
| `inspect_write` | unsafe | シリアライズプロパティの書き込み。`component_type` の扱いは `inspect_read` と同じで、`values` のプロパティはすべて同じ 1 つのコンポーネントに解決できなければ断ります。`object_paths` に最大 500 件のパスを渡すと、同じ書き込みを 1 つの Undo 操作でまとめて行い、1 つでも解決できなければ何も書きません。`asset_path` を渡すとアセットに書いて保存します。Prefab（Variant を含む）ではその中身が対象で、`object_path` にルートの名前を除いた相対パス（`Body/Hitbox`）を渡すと子を指せます。それ以外のアセットはメインアセットが対象です。保存を確かめたときだけ `saved: true` を返し、`overriddenBy` に、そのプロパティを上書きしていて新しい値にならなかったインスタンスを、開いているシーンからプロパティごとに 50 件まで並べます |
| `asset_create_folder` | unsafe | フォルダー作成（親も作る、冪等） |
| `asset_move` | unsafe | 移動・リネーム（GUID を維持） |
| `asset_delete` | unsafe | 削除。OS のゴミ箱へ移動するので、通常はそこから戻せます。フォルダーを渡すと配下すべてが対象です |
| `asset_refresh` | unsafe | ディスク上で変わったアセット・シェーダー・スクリプトを取り込みます。パスは要りません。スクリプトが変わっていたときだけ再コンパイルが始まり、レスポンスの `compiling` が true になります。CLI から呼ぶと、コンパイルとドメインリロードの終わりまで待って成否を返します |
| `asset_reimport` | unsafe | 指定したアセットかフォルダーを、変わっていなくても再インポートします |
| `asset_export_package` | unsafe | 指定したアセットを `.unitypackage` に書き出します。`.meta` ごと入るので、読み込み直すと GUID が戻り、そのアセットを指していた参照も残ります。マテリアルの一括変換やスプライトの再スライスのように参照を壊しうる操作の前に、退避を取る用途で使えます。書き出し先はプロジェクトの外なので `destination` は必須で、既にファイルがあるときは `overwrite` を渡さない限り残します。書き出しは一時ファイルに行ってから置き換えるので、失敗したときは前のファイルがそのまま残ります。`include_dependencies` は参照グラフをすべて辿るため、キャラクター1体でプロジェクトの大半に届くことがあります。レスポンスは実際に書けたバイト数を返します |
| `scene_open` | unsafe | シーンを開く（未保存があれば拒否） |
| `scene_save` | unsafe | 保存。`path` を渡すと Save As になります。コピーを書き出すのではなく、開いているシーンがそのパスに切り替わります |
| `scene_create` | unsafe | 新規シーン |
| `prefab_create` | unsafe | シーンオブジェクトを Prefab 化 |
| `prefab_instantiate` | unsafe | Prefab をシーンに配置。生成したインスタンスが選択状態になります |
| `prefab_apply` | unsafe | インスタンスのオーバーライドを Prefab へ適用。`confirm: true` が必要。Undo で戻せず、その Prefab の全インスタンスに及びます |
| `menu_execute` | unsafe | メニュー項目の実行 |
| `play_mode_play` | unsafe | 再生開始。Enter Play Mode Settings で Reload Domain を無効にしていなければ、ドメインリロードで接続が一瞬切れます。`paused: true` を渡すと、1 フレーム進めたところで一時停止した状態で始まります |
| `play_mode_stop` | unsafe | 停止。こちらも Reload Domain が有効なら接続が一瞬切れます |
| `play_mode_pause` | unsafe | 一時停止。Play Mode の外では、その旨のエラーで失敗します |
| `play_mode_unpause` | unsafe | 一時停止解除。Play Mode の外では同じくエラーで失敗します |
| `play_mode_step` | unsafe | フレームを進める。必要なら先に一時停止します。`count` で 1〜1000 フレームをまとめて進められ、レスポンスには到達フレームと経過秒数が入ります。`paths` を渡すと、進めた直後のそのフレームのまま `reflect_read` と同じ形で読めます。`animators` にオブジェクトのパスを渡すと、そのフレームでの Animator の状態（各レイヤーの状態名・進行度・遷移中か・パラメータの値）が同じレスポンスに入ります。状態の進行度はプロパティではないので `paths` では読めません。Play Mode の外では同じくエラーで失敗し、測定値は付きません。`count` の代わりに `seconds` を渡すと、`Time.time` がその秒数だけ進むまで進めます（上限は `max_frames`、既定 2,000 フレーム）。`changes: true` と `paths`（1〜20 本）を渡すと、1 フレーム進めるごとに読み、値が変わったときだけ `[frame, time, value]` を記録して `changes` に返します。1 フレームの中で 2 回変わった値は 1 回に見えます。記録は 1 本あたり 200 件までで、超えたら最初の 199 件と最後の 1 件を残して `truncated: true` を付けます。読めないパスは最初のエラーだけを返し、消えたオブジェクトは null になります。`until` に bool を返す C#（`GameObject.Find("Boss").GetComponent<Enemy>().health <= 0` のような式だけでもよい）を渡すと、進める前と 1 フレームごとに評価し、最初に true になったフレームで止めます。`count` がなければ `max_frames` まで進めます。`changes` と一緒に使うと、そのフレームまでの変化が同じレスポンスに入ります。レスポンスの `stopReason` は止まった理由（`count`、`seconds`、`max_frames`、`until`、`until_error`、`play_mode_ended`）で、`until_error` のときは `untilError` に理由が入ります |
| `animator_create` | unsafe | Animator Controller のアセットを作り、`object_path` を渡せばその GameObject に付けます（Animator が無ければ足します）。編集する `animator_*` は11本あるのに作る手段が無く、空のプロジェクトからは11本すべてに手が届きませんでした。作られるのは Base Layer が1つだけの空の Controller で、中身は `animator_add_state` と `animator_add_parameter` で埋めます |
| `animation_clip_create` | unsafe | 空の AnimationClip アセットを作ります。状態にはモーションが要り、他に作る手段がありませんでした。カーブは持ちません。クリップの長さはカーブから決まるので、ここで設定する長さはありません。カーブを入れるのは `animation_clip_write_curves` です。ループはカーブではなく設定なので、ここにあります |
| `animation_clip_write_curves` | unsafe | AnimationClip に float カーブを書きます。1本ずつではなく複数まとめて渡します（揺れ・回り込み・うなずきで3本になるため）。各カーブは対象の子パス・コンポーネント型・シリアライズされたプロパティ名・キー列で指定します。接線は Animation ウィンドウの Auto と同じ形に均されます。1本でも解決できなければ何も書きません。長さはキーから決まるのでレスポンスで返します |
| `animator_add_layer` | unsafe | 空のステートマシンを持つレイヤーを追加。Unity では `weight` の既定が 0 なので、無効にした状態で始めるのでなければ 1 を渡します |
| `animator_remove_layer` | unsafe | レイヤーと、その中のステート・遷移・ステートマシンを削除。後ろのレイヤーは番号が 1 つずつ繰り上がります |
| `animator_add_state` | unsafe | ステートを追加。空のステートマシンに最初に入れたステートが既定ステートになります。名前は Unity が一意にするので、実際に付いた名前を返します |
| `animator_remove_state` | unsafe | ステートを削除。そのステートへ入る遷移も Unity が一緒に消すので、その本数を返します |
| `animator_set_state` | unsafe | 1 つのステートのモーション・速度・Write Defaults・タグ・ノード位置を変更。渡した引数だけが変わります |
| `animator_set_write_defaults` | unsafe | レイヤー全体、またはコントローラー全体の Write Defaults をまとめて設定。`animator_audit` が報告する食い違いは、これで直します |
| `animator_add_transition` | unsafe | 遷移を追加。`from_state` を省くと Any State からの遷移になります。条件は `{parameter, mode, threshold}` のオブジェクトの配列で渡します。パラメーターの型が答えられないモードは拒否します。黙って一度も成立しない遷移を作ることはありません |
| `animator_remove_transition` | unsafe | 遷移を番号で削除。削除すると後ろの番号がずれるので、続けて消すときは毎回読み直します |
| `animator_add_parameter` | unsafe | パラメーターを追加。すでにある名前は、勝手な別名で 2 つ目を作らずに拒否します |
| `animator_remove_parameter` | unsafe | パラメーターを削除。その名前を指したままの条件を Unity は消しません。その条件は二度と成立しなくなるので、残った条件を返します |

## 描画・シェーダーのデバッグ

| ツール | 冪等性 | 用途 |
|---|---|---|
| `render_sheet` | unsafe | 複数の画像を 1 枚に並べます。`crop`（左上を原点とする 0〜1 の `x`・`y`・`width`・`height`）を渡すと、どの画像からも同じ部分を切り抜いて並べるので、小さな違いを拡大して見比べられます。1 枚だけ渡せば切り抜きと拡大・縮小になります。`cell_width` は 1 枚ぶんの幅です。Python などの外部ツールは要りません |
| `render_compare` | safe | 2枚のキャプチャの差を数値で返す（差分ピクセル数・平均/最大デルタ・バウンディングボックス・グリッド） |
| `render_capture_ab` | unsafe | そのままの状態で 1 枚撮り、指定したオブジェクトを隠してもう 1 枚撮って、何が変わったかと、何もしなくてもどれだけ変わるかを一緒に返します。止まっているつもりのシーンでも 2 枚は一致しません。アニメーション、水面、パーティクル、時間方向のアンチエイリアスはフレームごとに動くので、その動きより小さい差には意味がありません。これは 2 枚の絵を見比べても分からない判断です。オブジェクトはレスポンスを返す前に戻します。コールが取り消されたときもドメインリロードが起きたときも戻ります（`execute_code` で隠した場合、Editor が止まると隠れたままになります）。PNG を 3 枚 `save_path_prefix` の下に書きます。`settle_frames` は、シーンを変えてから撮るまでに通す Editor のフレーム数で、そのあいだ毎フレーム 1 回カメラを描画します（1〜300）。`hide` の代わりに `change_code` と `restore_code` を渡すと、マテリアルのプロパティやライトなど、オブジェクトを隠す以外の変更を比べられます。どちらも 1 枚目を撮る前にコンパイルし、`restore_code` は最後に撮ったあと、取り消されたとき、ドメインリロードが起きたときに実行します。`render_at` は `capture_screenshot` と同じです |
| `render_capture_buffer` | unsafe | 描画パイプラインが途中で作るバッファを画像として保存します。`depth` / `normals` / `motion` / `opaque` のいずれか。泡・霧・輪郭線などのパスが実際に読んでいるのはこちらで、画面に見えているシルエットとは限りません。深度は灰色の濃淡と、写っている最短・最長の距離（メートル）で返るので、ピクセルの値を距離に戻せます。灰色 0 は遠平面で、そこには何も描かれていません。パイプラインがそのバッファを作っていないときは、有効にする設定の名前を挙げて断ります（そのまま撮ると全ピクセル 0 の画像になり、深度では「何も無いシーン」に見えてしまうため）。スクリプタブルレンダーパイプライン専用です |
| `render_profile_frame` | safe | 一定フレーム数を採って、1 フレームの時間と確保したメモリがどこへ行ったかを返す。CPU 合計、メインスレッド、レンダースレッド、GPU の各時間を中央値と最悪フレームで、あわせて 1 フレームあたりの確保バイト数と確保回数を返します。ドローコールや三角形の数は返しません（`render_stats` が最後のフレームのものを返すため）。`markers` に自前の ProfilerMarker 名を渡すと一緒に採ります。CPU 時間は名前のまま、GPU 時間は `<名前> (gpu)` で返します。レンダーパスの CPU 時間はコマンドを記録する時間だけなので、パスの重さは GPU 時間で見ます。GPU 時間が出なかった marker は 0 を返さずに `silentGpu` に名前だけ挙げます。名前が分からないときは `top` に件数（1〜50）を渡すと、重い marker を順に返します。メインスレッドは自身の時間（`mainThreadBySelf`）と子を含む時間（`mainThreadByTotal`）、ほかのスレッドは自身の時間、GPU は GPU 時間で並べます。値は 1 フレームあたりの平均です。Profiler の記録で遅くなる分が `counters` に混ざらないように、同じフレーム数をもう一度採ります。採ったフレームは Profiler ウィンドウの履歴に加わります。`--headless` やバッチ起動では Unity がカメラを自動では描画しないので、GPU の順位を得るには毎フレーム `Camera.Render` を呼びます。**数字が意味を持つのは Play モード中**で、Edit モードでは Editor が自分のウィンドウを描いている時間になります。どちらを測ったかはレスポンスの `playing` に出ます。`codeOptimization` が `debug` のときは C# が最適化なしで動いていて、スクリプトの時間が Release より長く出ます。メインスレッド・レンダースレッド・GPU の時間は frame timing manager が値を出したときだけ返り、出なかったものは 0 を返さずに `silent` に名前だけ挙げます（Player Settings の Frame Timing Stats が必要で、Editor ではそれだけでは足りません。実機ビルドで正しく出ます） |
| `render_pipeline_info` | safe | 実効 RP、色空間、Graphics API、品質レベル。Quality 側の RP 上書きも併記 |
| `render_camera_info` | safe | カメラと view / projection / GPU projection 行列 |
| `shader_errors` | safe | シェーダーのコンパイルエラー。シェーダーはエラーを出さずに magenta 表示になるので、明示的に確認する必要があります。パスを省いた一括チェックの対象は Assets 配下だけです。パッケージ内のシェーダーは含みません |
| `shader_info` | safe | パス数、プロパティ、キーワード空間、render queue |
| `shader_batching_check` | safe | SRP Batcher がそのシェーダーのマテリアルデータを GPU に置いたままにできるか、できないなら何が妨げているか。「SetPass が何千も出ているのはなぜか」に答えるためのものです。**非互換なシェーダーが 1 本あると、それで描かれるものすべてのバッチが切れます**が、Editor はシェーダーインスペクターで 1 本ずつ見る以外に知らせてくれません。返す理由には原因になっているシェーダー変数の名前が入るので、どれを宣言し直すか移すかが分かります（例: `UnityPerMaterial var is not declared in shader property section (_Downscaling)`）。`scope: scene` で開いているシーンが描画に使う全シェーダーを、`path` / `name` / `object_path` で 1 本ずつ調べます。**Built-in パイプラインでは断ります。** 比較する相手のバッチャーが無いためです。サブシェーダーが 0 本（コンパイルに失敗している）のシェーダーは、検査せずその旨を返します |
| `material_read` | safe | マテリアルの現在値・有効キーワード・render queue。`path` でマテリアルアセットを指定できます。`object_path` でシーン上の GameObject を指定すると、その Renderer が描画に使っているマテリアルをスロットごとに返します。全スロットを読むときは、値ではなくプロパティ数だけを返します。Renderer 1 つに数十のマテリアルが設定され、その 1 つずつが数百のプロパティを持つことがあるためです。値が必要なときは `slot` で 1 つに絞ります。`property` に文字列を渡すと、名前にそれを含むプロパティだけを返します。lilToon のような数百のプロパティを持つシェーダーでは、1 つ確認するのにレスポンスが 32,743 バイトから 653 バイトになります。シェーダーが見つからない・サポートされていない場合は、その理由を `shaderProblem` に入れます（magenta になる原因はこれです）。アセットではないマテリアルも、`path` が null の項目として省かずに返します。複数のオブジェクトをまとめて読むときは `object_paths` に最大50件渡します。`group` を付けると、同じ内容のマテリアルを1つにまとめ、それを使っているオブジェクトのパスを並べて返します（「この300個は同じマテリアルか」を訊くのに300個分の全文は要らないため。実測 104,142バイト → 3,213バイト）。まとめる基準は内容で、個体でも名前でもありません（同じ設定なら別名でも1つにまとめ、名前は `names` に並べて返します）。読めなかったものはその項目だけが `error` になり、他は返ります。300個を1件ずつ読むと300回・744KBかかりました |
| `material_create` | unsafe | マテリアルアセットを作ります。`shader` を省くと、そのプロジェクトのレンダーパイプラインが描くシェーダーを使います。URP のプロジェクトに `Standard` を当てて紫にしないためです。`Assets/` 配下の足りないフォルダは作り、`.mat` は省いても付きます。同じ場所に既にあるときは拒否し、`overwrite` で置き換えます。値の設定は `material_set`、Renderer への割り当ては `inspect_write` です |
| `material_set` | unsafe | プロパティ / キーワード / render queue を変更。色やベクトルは `[x,y,z,w]` の配列でも渡せます。`object_path` と `slot` で Renderer 経由でも指定できます。その場合は共有マテリアルを書き換えます。Renderer ごとのコピーは作らないので、そのマテリアルを使っている他の Renderer も変わります。アセットの .mat ファイルはその場でディスクに書かれます。Undo してもファイルの内容は戻りません |
| `scene_settings` | unsafe | シーンが GameObject の外に持つ照明と環境。skybox、環境光、フォグ、反射の 20 項目を `property` / `value` で読み書きします。これらは `RenderSettings` にあり、シーン全体で 1 つでパスを持たないので `inspect_write` からは届きません。`sun` にはシーン上の Light をパスで、`skybox` と `customReflection` にはアセットパスを渡します。空文字を渡すと参照を外します。`customReflection` は `defaultReflectionMode` を `Custom` にしないと反射に使われません。変更は Undo でき、シーンを dirty にするので `scene_save` で保存します |
| `render_stats` | safe | 最後に描かれた1フレームの費用。draw call、SetPass、三角形、頂点、影を落とす数と、バッチングが何をどれだけまとめたか。安くする変更の前後で取ると、主張が形からの推測でなく実測になります。開いている全シーンを含む Game ビュー全体の数字で、特定のオブジェクトのものではありません。Game ビューが閉じている・隠れていると値は古いままなので、変更後は開いてから読み直します。**複数フレーム進めた直後の値は1フレーム分とは限りません** — 5フレーム進めて読むと draw call が 80、1フレームなら 16 でした。比べる2つの値は、同じフレーム数だけ進めてから取ること。1フレーム分の数字が要るなら1フレームだけ進めて読みます。frameTime と renderTime は Unity 側が非推奨としていて Editor では異常値を返すため、載せません |
| `gpu_readback` | unsafe | バッファ / テクスチャを読み戻し、統計（min / max / mean / zeroCount / allZero / histogram）と `samples` 件の生の値を返す。テクスチャは 32 bit の 1 チャンネルとして読むので、数値は赤成分だけを表します |

## Timeline（動画制作・ライブ）

`com.unity.timeline` がある時だけ現れます。

| ツール | 冪等性 | 用途 |
|---|---|---|
| `timeline_inspect` | safe | トラック / クリップ / バインディングと director の時刻。ControlTrack を辿って子 Timeline を再帰展開する（ライブの多層構造向け）。`track` はグループの中のトラックにも当たるので、複数返ることがあります |
| `timeline_evaluate` | unsafe | director を時刻 / フレームに評価（Play mode 不要）。`capture_screenshot` と組んで1コマ検証。評価した値はシーンオブジェクトに書き込まれ、Undo では戻せません |
| `timeline_edit_clip` | unsafe | 1クリップの start / duration / 表示名 / ease / blend / 速度。リクエスト値でなく実効値を返します。効かなかった引数は、理由付きで `ignored` に入れます |
| `timeline_shift_clips` | unsafe | リップル編集。指定時刻以降をまとめてずらす。0秒を割る場合は1つも動かさず拒否 |
| `timeline_set_track` | unsafe | mute / lock / リネーム / バインディング。トラックの型に必要なコンポーネントを自前で解決（Animation なら Animator）。バインディングは PlayableDirector に入るシーン側の情報なので `.playable` は書き換わらず、`scene_save` が要る。mute / lock / リネームは資産側なので `.playable` が保存される |
| `timeline_delete` | unsafe | トラック / クリップの削除。グループは配下ごと。Undo 可能なので確認を求めない |
| `timeline_create` | unsafe | Timeline アセットの新規作成。`object_path` か `instance_id` を渡したときだけ、その GameObject に PlayableDirector を付けます。トラック追加の前提となる唯一の入口。アセットを書き込む際に、プロジェクト内の未保存アセットをすべて保存します |
| `timeline_create_track` | unsafe | トラック追加（activation / animation / audio / control / group / playable / signal）。グループへのネストとバインド同時指定可 |
| `timeline_create_clip` | unsafe | クリップ追加。`control_source` で ControlTrack のネストを一発で構成、`animation_clip` で AnimationClip を指定 |

編集系は、書き込んだ後に読み直した実効値を返します。Timeline の setter は、クリップ型が対応していない値をエラーを出さずに無視します。Activation クリップの速度が、その例です。リクエスト値をそのまま返すと、変更されたように見えてしまうためです。

作成系は、対象の Timeline がまだアセットでなければ着手前に拒否します。Timeline はその状態だとトラックをメモリ上にしか作らず、後から永続化する公開 API が無いためです。

`timeline_evaluate` は、評価した値をバインド先のシーンオブジェクトに書き込んだまま残します。そのためシーンが変更済みになり、Undo でも戻せません。再生中に呼ぶと、director は一時停止したままになります。Timeline のツールに、再開する手段はありません。

## Recorder（書き出し）

`com.unity.recorder` と `com.unity.timeline` が揃っている時だけ現れます。

| ツール | 冪等性 | 用途 |
|---|---|---|
| `recorder_add_track` | unsafe | Timeline に Recorder トラックを追加し、director を再生するだけで録画にする。mp4 / webm / mov と png / jpeg / exr、入力は game view / カメラ / RenderTexture、解像度指定可。トラックを追加する際に、プロジェクト内の未保存アセットをすべて保存します |
| `recorder_list` | safe | その Timeline が何をどこへ書き出すか（形式・出力先・有効/無効） |

Recorder は Timeline のトラックとして扱います。フレームレートが Timeline 側から決まるので、録画と Timeline の時刻が一致します。Recorder API のバージョン差の影響も受けにくくなります。`output_path` を省くと、`Assets` と同階層の `Recording` フォルダーに Timeline 名で書き出します。

## 内部状態とコード実行

| ツール | 冪等性 | 用途 |
|---|---|---|
| `search_query` | safe | Editor の検索を1回の問い合わせで使います。`h:` はシーン、`p:` はプロジェクト、`t:` は型、`ref:` は参照、`p(name)` は serialize されたプロパティの比較です。`h: t:meshrenderer p(castshadows)!="Off"` のような複合条件が1回で書けます。シーンの結果には他のツールが取る `objectPath` が付きます。**Unity のクエリ言語なので、理解されない語は失敗せず絞り込みが効かないだけ**です。件数を期待値と突き合わせてください |
| `asset_broken_references` | safe | 参照先を失ったフィールドを探します。**id は残っていて中身が null** のものだけを挙げるので、もともと未設定のフィールドとは区別されます。スクリプトが解決できないコンポーネントも一緒に報告します。`scope` は `scene` / `assets` / `both`。アセット走査は `max_assets` と `max_seconds` で打ち切り、どちらで止まったかを返します |
| `editor_state` | safe | Editor がいま応答できるかを、他のツールが要るメインスレッドを使わずに読みます。取り込み・コンパイル・モーダルダイアログがメインスレッドを掴んでいる間は、**それを報告するはずのツールも含めて全部が列に積まれます**。`queueDepth` が伸びて `reqCount` が動かないのが詰まりの形で、ダイアログが掴んでいればその名前も出ます。コールが返ってこないときに最初に聞くもの |
| `editor_quit` | unsafe | Editor を終了します。シーン・Prefab・ウィンドウに保存していない変更があるとき、Play モード中、テストの実行中は、それを挙げて断ります。`discard: true` で変更を捨てて終了します。変更のあるアセットは終了時に保存されます。シェルからは、終了まで待つ `isuzu-unity-cli close` を使ってください |
| `animator_set_parameter` | unsafe | 実行中の Animator のパラメータを設定します（Bool / Trigger / Int / Float）。**Play mode 限定**で、停止中は「既定値は controller 側にある」と案内して拒否します。無い名前を渡すと、現存するパラメータの一覧を添えて拒否します |
| `reflect_read` | unsafe | 型とメンバーパスで private を含む live な状態を読む。`Renderer.material` のような getter は読むだけで共有アセットをインスタンス化するので、`sharedMaterial` を読んでください。複数まとめて読むなら `paths`（最大50本）。結果はリクエストしたパスをキーにした辞書で返り、読めなかった1本はその要素だけが `error` になります。Collider の `bounds` を読むときは物理へ同期してから返します |
| `reflect_find_type` | safe | ロード済み型の検索 |
| `execute_code` | unsafe | C# スニペットのコンパイル・実行（専用ツールで届かないときの最後の手段）。コンパイルエラーは、送ったスニペットの中の行と列で返します。スニペットからは `McpSnippet` の `PathOf(go)`（ツールと同じ `[k]` 付きのパス）、`Find(path)`、`IdOf(obj)`、`All<T>(includeInactive)` を using なしで使えます。`IdOf` と `All` は Unity 2022.3 と 6.5 の API の違いを吸収します |

## 入力シミュレーション（Editor の GUI コードパスへ）

詳細は [Editor 入力シミュレーション・記録・再生](input-tools.md) を参照してください。

| ツール | 冪等性 | 用途 |
|---|---|---|
| `input_pointer` | unsafe | マウスの移動・クリック・ドラッグ・スクロールを合成 |
| `input_key` | unsafe | キー入力を合成 |
| `input_record` | unsafe | 人間の操作を記録して JSON に書き出す |
| `input_replay` | unsafe | 記録した入力を送り直す。`then_capture` でキャプチャまで一続きにできる |

## ビルド

| ツール | 冪等性 | 用途 |
|---|---|---|
| `build_settings` | safe | 実効ビルドターゲット、ビルドに入るシーン、モジュールの有無 |
| `build_player` | unsafe | プレイヤービルド。`syncWaitMs`（既定 3 秒）を超えれば job になります |
| `build_report` | safe | 直前のビルドに何が入っていて、どれだけ重かったか。Unity が Library の横に書くレポートを読みます。**ビルドの中を見る手段はこれまでありませんでした**（`build_player` は作って終わりです）。返すのは、結果と合計サイズと所要時間、アセット種別ごとの合計、重い順の個別アセットとそのパス、そして時間のかかったビルドステップです。`compare_with` に 2 つ目のレポートを渡すと、**2 つのビルドの差**——何が増え、何が太り、何バイト変わったか——を返します。「なぜ大きくなったのか」に答えられるのはこの形だけです。ビルドフォルダーではなくレポートを読むので、出力を消したあとでも答えられます |
| `build_switch_target` | unsafe | ビルドターゲット切替（再インポートを伴う） |
| `project_settings` | unsafe | `ProjectSettings/` 配下の設定を読み書き。`section` は player / quality / graphics / tags / physics / physics2d / time / audio / input / editor / build / memory / navigation / presets の 14 種です。`property` にはシリアライズ名（`m_Gravity`）を渡します。丸ごとの名前に当たらなければ部分一致で検索し、`m_QualitySettings.Array.data[0].shadowDistance` のように配列や構造体の中まで降りて探します。一覧は最上位だけで、200 件で打ち切ると `truncated` が付きます。書き込みは Undo でき、ディスクへは `AssetDatabase.SaveAssets` で届きます。**この保存はプロジェクト内の未保存アセットをすべて書き出します**。設定ファイル1つだけを書く手段は Unity 側にありません。レスポンスにもその旨が入ります。`properties` に配列を渡すとまとめて読み、`values` にオブジェクトを渡すとまとめて書きます。**まとめ書きは1つでもパスが見つからなければ何も書きません** — レイヤーの衝突行列のように、片方だけ書くと行列が自分と矛盾するためです |

## 公開条件と制限

- 画面から読み取るキャプチャは Windows 限定です。対象は `inspector` / `hierarchy` / `project` / `console` / `window:<title>` と、名前が `_window` で終わるものすべてです。手前に別のアプリケーションがあると `window_occluded` で拒否します。同じ Editor の浮いたウィンドウが重なっている場合は検出できません。`game` と `scene` は全プラットフォームで動きます。パネルをキャプチャするとそのウィンドウが手前に出るので、Editor を見ている人の画面が切り替わります。
- `test_run` / `test_results` は `com.unity.test-framework` が入っているときだけ現れます。Unity の既定パッケージなので、通常は入っています。専用のアセンブリに分けて、test-framework パッケージの有無で制約しています。そのため無い環境では、この 2 つが一覧に出ないだけです。パッケージ全体は変わらず動きます。
- Unity Hub の操作（Editor やモジュールのインストール）は提供しません。Hub 自身に CLI があります。未インストールのビルドターゲットを指定したときは、実行すべき Hub のコマンドを返します。
- MCP の URL に `?group=diagnostics,authoring` のようにグループを付けると、`tools/list` がそのグループだけを返します。グループは `diagnostics` / `authoring` / `rendering` / `timeline` / `build` / `code` / `input` の 7 つです。CLI では `isuzu-unity-cli tools --group <name>` で同じ絞り込みができます。コール自体は、絞り込みの影響を受けません。

## 注意点

- 編集系ツールが受け取る `object_path` は、`scene_browse_hierarchy` が返すものです。非アクティブなオブジェクトも解決できます。兄弟に同名がいるときだけ、`/Canvas/Button[1]/Text` と添字が付きます。名前の中の `/` と、`[数字]` で終わる名前の `[` には、前に `\` が付きます。名前の中の `\` は `\\` になります。

  Prefab を開いている間は例外です。`scene_browse_hierarchy` が返すのは、背後のシーンのパスのままです。`gameobject_` と `inspect_` のツールは Prefab の中身を見るので、そのパスを解決できません。
- Play Mode 中のシーン編集は、成功したように見えて終了時に破棄されます。その状況ではレスポンスに `playModeWarning` が付きます。アセットの変更は残るので、そちらには付きません。
- 削除は確認を求めません。その代わり、通常は元に戻せます。確認を求めるのは `prefab_apply`、`editor_dialog_press`、`package_resolve` の 3 つです。どれも元に戻せないためです。

  アセットは OS のゴミ箱へ移動し、フォルダーを渡した場合は配下すべてが移動します。GameObject は Undo で戻せます。ただし未保存シーンへの上書きは拒否します。これだけは Undo でも戻せないためです。
- `gameobject_set_transform` は RectTransform も動かしますが、書き込むのは `localPosition` です。そのため `m_AnchoredPosition` の値は 1 回分遅れて追いつきます。書き込んだ直後に `inspect_read` で読み直すと、実際には動いているのに古い値が返ります。読み直して確かめるなら `reflect_read` を使うか、1 コール置いてください。
- `execute_code` のコードはメソッドの本体に置かれるので、using ディレクティブを書くとコンパイルエラーになります。`System`、`System.Collections`、`System.Collections.Generic`、`System.IO`、`System.Linq`、`System.Reflection`、`System.Threading.Tasks`、`UnityEngine`、`UnityEditor`、`UnityEngine.SceneManagement`、`UnityEditor.SceneManagement` は最初から取り込まれています。`Object` は `UnityEngine.Object` を指します。それ以外の型は `UnityEngine.Rendering.Volume` のように完全な形で書いてください。
- `execute_code` のコードからは、private と internal の型やメンバーも、public と同じ書き方で呼べます。リフレクションは要りません。使えるのはスニペットの中だけで、同じコードをプロジェクトのスクリプトに書くとコンパイルエラーになります。非公開の API は Unity やパッケージの更新で予告なく変更されることがあります。
- `execute_code` は Undo の対象になりません。オーサリングは専用ツールを使ってください。
- `execute_code` のスニペットがシーンを保存したあと、そのシーンに保存されていない変更が残ったときは、応答の `unsavedScenes` にそのシーンのパスが入ります。`Undo.RecordObject` で記録した変更は、スニペットが保存する前に書き込まれます。
- `execute_code` ではスニペット本体で await を使えます。`McpSnippet.NextFrame()`、`Frames(n)`、`Until(condition, timeoutSeconds)` と取り消しの仕様は [async とフレーム待ち](async-snippets.md) を参照してください。
- オブジェクト型の引数は、厳密な JSON のオブジェクトを文字列にしたものも受け付けます。`{x, y, z}` と書かれたベクトルの引数は、カンマ区切りの数値（`"1,2,3"`）と 2〜4 個の数値の配列も受け付け、順に x / y / z / w に入れます。それ以外の文字列は推測せずに断ります。
- 先頭が `/` でないパスがシーンのルートから解決できないときは、非アクティブなものを含めて名前が完全に一致するオブジェクトを探します。1 つならそれを使い、複数あればパスを 10 件まで並べて断ります。
