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
