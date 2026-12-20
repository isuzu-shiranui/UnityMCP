# Async execute_code snippets and frame waits

Use top-level `await` in `execute_code` to keep local variables across waits:

```csharp
var camera = Camera.main;
camera.backgroundColor = Color.red;
await McpSnippet.Frames(8);
return camera.backgroundColor;
```

`McpSnippet.NextFrame()` waits for the next `EditorApplication.update`. `Frames(n)` waits for n updates. They request PlayerLoop updates and repaint all views while waiting. An Editor update does not guarantee that a camera rendered or that its output converged. Use `capture_screenshot` with `warmup_frames` when a camera must render explicitly on each frame.

`McpSnippet.Until(() => condition, timeoutSeconds)` evaluates its condition on each Editor update. It completes when the condition is true, throws `TimeoutException` when the timeout expires, and propagates exceptions from the condition through await.

Logs and `McpSnippet.Token` belong to each execution, including Until callbacks and await continuations. Do not use `ConfigureAwait(false)`: Unity APIs require the main thread.

Work exceeding the synchronous wait (3 seconds by default, `syncWaitMs`) returns a job id. The CLI waits for the job by default, for up to 120 seconds. Change that with `--wait-timeout`, or use `--no-wait` to receive the job id.

`job_cancel` and REST `POST /jobs/<id>/cancel` return the same outcomes:

| outcome | Meaning |
|---|---|
| `cancelled_before_start` | Cancelled before execution; no side effects occurred. |
| `cancel_requested` | Requested cancellation of an async snippet's token. Helper waits end with `OperationCanceledException`. |
| `already_started` | Synchronous work is running and cannot be interrupted. |
| `already_finished` | Work has already ended. |

A cancellation request does not guarantee the snippet stops. It can catch the exception and continue, and finally blocks run. The `cancelled` field is true only for `cancelled_before_start`.

Domain reload and server shutdown fail pending snippets with `execution_interrupted`. The CLI does not repeat the original call because execution has already started. Losing the server connection while following a job also ends the wait. Check the side effects before repeating the call.

An await appearing only inside a lambda, anonymous method or local function does not make the snippet wrapper async. Await its result in the snippet body to wait for it. `await foreach` and `await using` are supported. `render_capture_ab` requires synchronous `change_code` and `restore_code`.
