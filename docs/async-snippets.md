# execute_code の async とフレーム待ち

`execute_code` のスニペットでは `await` を使えます。ローカル変数は待機の前後で保持されます。

```csharp
var camera = Camera.main;
camera.backgroundColor = Color.red;
await McpSnippet.Frames(8);
return camera.backgroundColor;
```

`McpSnippet.NextFrame()` は次の `EditorApplication.update` まで待ちます。`Frames(n)` は n 回の update を待ちます。待機中は PlayerLoop の更新とビューの再描画を要求します。これらは Editor の update が進むことを表し、カメラが描画されたことや描画結果が収束したことは保証しません。カメラを毎フレーム明示的に描画する必要がある場合は `capture_screenshot` の `warmup_frames` を使ってください。

`McpSnippet.Until(() => condition, timeoutSeconds)` は Editor の update ごとに条件を評価します。条件が true になると完了し、時間内に true にならなければ `TimeoutException` で終わります。条件が投げた例外は呼び出し元の await に伝わります。

```csharp
await McpSnippet.Until(() => !EditorApplication.isCompiling, 30);
return "ready";
```

## 同じフレームを繰り返し測る

`McpSnippet.Measure` は、同じ長さの区間を Profiler で何周か測り、marker ごとの時間と呼び出し回数を周ごとに JSON ファイルへ保存します。前と後のファイルを [`isuzu-unity-cli profile-diff`](cli.md#profile-diff) に渡すと、周ごとのばらつきと区別して差を比べられます。

```csharp
var cam = Camera.main;
var n = 0;
await McpSnippet.Until(() => (n = <落ち着いたと言える条件> ? n + 1 : 0) >= 60, 300);
return await McpSnippet.Measure("Logs/before.json", frames: 120, laps: 3,
    step: i => cam.transform.position = new Vector3(0, 2, i * 0.1f));
```

| 引数 | 内容 |
|---|---|
| `savePath` | 保存する JSON ファイル。プロジェクトからの相対パスで書けます。プロジェクトの `Temp` は Unity が終了時に消すので、閉じた後に比べるファイルは置きません。 |
| `frames` | 1 周のフレーム数。1〜300、既定は 120。 |
| `laps` | 周の数。1〜20、既定は 3。1 周だけではばらつきが分かりません。 |
| `step` | 各フレームの前に、周の中のフレーム番号（0 から）を渡して呼びます。カメラや物を動かす処理を書きます。周の前にも `step(0)` を呼び、`settleFrames` だけ待ってから測り始めます。ここに書いた処理の時間は `EditorLoop` に入るので、測りたい処理はゲーム側のコードで動かします。 |
| `deltaTime` | 1 フレームで進めるゲーム内の秒数。0 なら時間を固定しません（既定）。指定すると `Time.captureDeltaTime` を測る間だけ設定し、終わると戻します。 |
| `timeoutSeconds` | 待つ上限。既定は 600 秒。フレームが進まないときも、この時間で `TimeoutException` になります。 |
| `beginLap` | 各周の最初に、周の番号（0 から）を渡して呼びます。前の周で変わったシーンの状態を元に戻す処理を書きます。`step(0)` より先に呼びます。 |
| `settleFrames` | 周の前に、測らずに進めるフレーム数。0〜3600、既定は 5。 |
| `warmupLaps` | 測る前に、同じ手順で回して結果に入れない周の数。0〜20、既定は 0。前の周で読み込んだデータが残って、周を重ねるほど速くなる場面で使います。`beginLap` には負の番号を渡し、最後が -1 です。 |

戻り値は保存先、周ごとの `frameMs`（中央値・P95・最大値）、`codeOptimization`、描画スレッドの構成（`renderingThreading`）、時間の長い marker 10 件です。すべての marker はファイルにあります。Editor は 1 秒ごとに、非同期読み込みで開いたファイルを閉じます。読み込み中はその完了を待つので、フレームが 100 ms 以上延びることがあります。プレイヤーにはない処理なので、その時間を除いた値を `frameMsWithoutFileClosing` に出します。時間を取れなかったときは出しません。Profiler を動かしたまま測るので、時間には記録の負荷も含まれます。ウィンドウなしで開いた Editor では、[描画スレッドを使う引数](cli.md#ヘッドレスで開く)を付けて起動してから測ります。このとき `Measure` は、GPU の時間を正しく読むため、フレームごとに前のフレームの GPU の完了を待ちます。

`mainThread` は、メインスレッドが 1 フレームを何に使ったかの内訳です。周ごとに、全フレームの中央値を出します。次に何を軽くすればフレームが縮むかを、ここで見分けます。

| 項目 | 内容 |
|---|---|
| `busyMs` | メインスレッド自身の処理。marker のない時間も含みます。 |
| `waitRenderThreadMs` | 待ちのうち、描画スレッドが動いていた時間。 |
| `waitJobsMs` | 待ちのうち、描画スレッドは止まり、ジョブが動いていた時間。 |
| `waitOtherThreadsMs` | 待ちのうち、そのほかのスレッドだけが動いていた時間。音声のスレッドは数えません。 |
| `waitGpuOrOsMs` | 待ちのうち、CPU のどのスレッドも動いていなかった時間。ほぼ 0 なら、GPU を軽くしてもフレームは縮みません。 |
| `waitBatchModeMs` | ウィンドウなしの Editor だけにある、描画スレッドの完了待ち（`PostLateUpdate.BatchModeUpdate`）。 |
| `editorMs` | Editor 側の処理（再生モードのとき）。 |
| `profilerMs` | Profiler 自身の処理。 |

`waits` は、待ちの長い場所の上位 5 件です。最後の周の 1 フレームあたりの平均で、`meanwhile` に、その間にほかのスレッドが動かしていた marker を並べます。`UnityMCP.WaitForGpu` は、GPU の時間を正しく読むために `Measure` 自身が加える待ちです。ウィンドウなしの Editor だけにあります。描画スレッドを待つ時間が長いとき、仕事が多いのか、始まるのが遅いのかをここで見分けます。

`worstFrames` は、各周で最も長かったフレームです。`frame` は周の中の番号（`step` に渡る値）で、内訳とそのフレームの待ちの場所も付きます。周の始めに集中しているときは、位置が戻ったことによる読み直しが疑えるので、`settleFrames` を増やして変わるかを見ます。

`host` は、計測中の PC の状態です。周ごとに記録します。同じ版が一度だけ遅く出たときに、PC が遅かっただけかを見分けられます。

- `referenceMs`: 決まった計算にかかった時間。大きいほど、CPU の動作が遅かったことを示します。
- `otherCores`: ほかのプログラムが使っていた CPU のコア数（Windows のみ）。Unity のシェーダーコンパイラーなど、別プロセスの分も含みます。
- `gpuMemoryMB` と `gpuMemoryAllMB`: Unity と、すべてのプログラムの合計が使っている GPU メモリ（Windows のみ）。`gpuMemorySizeMB` はカードの容量、`gpuMemoryBudgetMB` は Windows が Unity に許している量です。周の始めと終わりのうち、余裕が少なかった方を記録します。カードがいっぱいになると、リソースが GPU の外へ移され、読み戻しを待つフレームが長くなります。

`loggedErrors` は、周ごとに Console へ出たエラーと例外の件数です。どのスレッドのものも、ジョブの中のものも数えます。エラーがあれば、`errorMessages` に多い順に 5 件まで出します。例外が出たコードは残りの処理をしないので、その分だけフレームが速く見えます。

ファイルには、プロジェクトのパス（`project`）と全パッケージの版（`packages`）も入ります。

静止と移動のように区間を分けるときは、保存先を変えて続けて呼びます。CLI は既定で 120 秒まで待つので、長い計測では `--wait-timeout` を指定してください。再生モードでは、ゲームのフレームが進むたびに 1 フレームと数えます。

## メモリの確保元を調べる

`McpSnippet.Allocations` は、マネージドメモリを確保したメソッドを、回数の多い順（`byCount`）と大きさの順（`byBytes`）に返します。

```csharp
var cam = Camera.main;
return await McpSnippet.Allocations(frames: 60, step: i => cam.transform.position = new Vector3(0, 2, i * 0.1f));
```

各行の `callers` は、確保したメソッドから呼び出し元へ最大 4 つを ` < ` で並べたものです。`count` と `bytes` は全フレームの合計、`frames` は確保があったフレームの数です。`collections` と `collectionMs` は、その間に起きた GC の回数と時間の合計です。`collectedIn` はその内訳で、GC が起きたスレッド（`thread`）と、それを囲む marker を内側から最大 4 つ（`markers`）を、時間の長い順に並べます。

| 引数 | 内容 |
|---|---|
| `frames` | 記録するフレーム数。1〜300、既定は 60。 |
| `step` | 各フレームの前に、フレーム番号（0 から）を渡して呼びます。 |
| `top` | それぞれの順位に出す行数。1〜50、既定は 10。 |
| `timeoutSeconds` | 待つ上限。既定は 600 秒。 |

再生モードではゲーム側の確保だけを数えます。`step` に書いた処理は Editor 側で動くので含まれません。

確保のたびに呼び出し元を記録するのでフレームが遅くなります。処理時間は `McpSnippet.Measure` で別に測ってください。

## Editor のコードから呼ぶ

`McpSnippet.Measure` と `McpSnippet.Allocations` は、`-executeMethod` で始めた処理など、`execute_code` の外の Editor コードからも呼べます。メインスレッドで呼びます。

```csharp
private static Task<JObject> run;

private static void Begin()
{
    run = McpSnippet.Measure("Logs/before-1.json", frames: 120, laps: 5, beginLap: lap => ResetTraffic(), settleFrames: 60);
    EditorApplication.update += Watch;
}

private static void Watch()
{
    if (run.IsCompleted)
    {
        EditorApplication.update -= Watch;
        EditorApplication.Exit(run.Status == TaskStatus.RanToCompletion ? 0 : 1);
    }
}
```

`step` と `beginLap` の呼び出しと `Task` の完了は、`EditorApplication.update` の中で行われます。`Wait()` や `Result` で待つとフレームが進まなくなるので、`IsCompleted` を見るか `await` で待ちます。`ContinueWith` の続きは別のスレッドで動くことがあるので、Unity の API を呼ぶ処理には使いません。途中でドメインがリロードされると計測は失われます。

## 取り消しとログ

`McpSnippet.Token` と収集したログは実行ごとに分かれます。複数のスニペットが同時に待機していても、Until の条件と await の続きでは呼び出し元のトークンを使います。`ConfigureAwait(false)` を使わないでください。Unity の API はメインスレッドで呼ぶ必要があります。

処理が同期の待ち時間（既定 3 秒、`syncWaitMs`）を超えると job id を返します。CLI は既定で job の終了まで最大 120 秒待ちます。`--wait-timeout` で時間を変えられ、`--no-wait` で job id を受け取れます。

`job_cancel` と REST の `POST /jobs/<id>/cancel` は同じ outcome を返します。

| outcome | 意味 |
|---|---|
| `cancelled_before_start` | 開始前に取り消しました。副作用は発生しません。 |
| `cancel_requested` | async のスニペットのトークンに取り消しを要求しました。ヘルパーの待ちは `OperationCanceledException` で終わります。 |
| `already_started` | 同期の処理が実行中で、取り消せません。 |
| `already_finished` | 既に終了しています。 |

`cancel_requested` はスニペットの停止を保証しません。スニペットが例外を捕まえれば続きは動き、finally も動きます。応答の `cancelled` が true になるのは `cancelled_before_start` の場合だけです。

ドメインのリロードとサーバー停止は待機中のスニペットを `execution_interrupted` で失敗にします。実行は既に始まっているため、CLI は元の呼び出しを再送しません。job の待機中にサーバーとの接続が失われた場合も待ちを終了します。副作用がどこまで発生したかを確認してから再実行してください。

ラムダ、匿名メソッド、ローカル関数の内部だけに await があるスニペットは同期の包み方を使います。それらの結果を待ちたい場合はスニペット本体で await してください。`await foreach` と `await using` も使えます。`render_capture_ab` の `change_code` と `restore_code` は同期で完了する必要があります。
