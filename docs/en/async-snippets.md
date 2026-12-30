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

## Measuring the same frames repeatedly

`McpSnippet.Measure` measures a stretch of frames over several laps with the Profiler, and saves the time and the calls of every marker in each lap to a JSON file. Give the files from before and after a change to [`isuzu-unity-cli profile-diff`](cli.md#profile-diff), which tells the change from the spread between laps.

```csharp
var cam = Camera.main;
var n = 0;
await McpSnippet.Until(() => (n = <the scene has settled> ? n + 1 : 0) >= 60, 300);
return await McpSnippet.Measure("Logs/before.json", frames: 120, laps: 3,
    step: i => cam.transform.position = new Vector3(0, 2, i * 0.1f));
```

| Argument | Meaning |
|---|---|
| `savePath` | The JSON file to save, relative to the project. Unity deletes the `Temp` folder of the project when it closes, so do not keep a file there to compare later. |
| `frames` | Frames in a lap, 1 to 300. Defaults to 120. |
| `laps` | How many laps, 1 to 20. Defaults to 3. A single lap says nothing about noise. |
| `step` | Called before each frame with its number within the lap, from 0. Move the camera or an object here. `step(0)` is also called before each lap, which starts `settleFrames` later. Its own time counts as `EditorLoop`, so run what you want to measure from the game instead. |
| `deltaTime` | Seconds of game time per frame. 0, the default, leaves time alone. Otherwise `Time.captureDeltaTime` is set for the measurement and restored after it. |
| `timeoutSeconds` | When to give up. Defaults to 600. Frames that stop advancing also end in a `TimeoutException` then. |
| `beginLap` | Called at the start of each lap with its number, from 0, before `step(0)`. Put back here what the lap before changed in the scene. |
| `settleFrames` | Frames to run before each lap without measuring them, 0 to 3600. Defaults to 5. |
| `warmupLaps` | Laps to run the same way first and leave out of the result, 0 to 20. Defaults to 0. Use it where each lap is faster than the one before because what was loaded stays. `beginLap` gets numbers below zero for them, ending with -1. |

It returns where the file is, `frameMs` per lap (median, P95 and worst), `codeOptimization`, how rendering is threaded (`renderingThreading`) and the 10 costliest markers. The file has every marker. Once a second the Editor closes the files that asynchronous reads opened, and waits for the reads under way, which can add 100 ms or more to a frame. A player does not do this, so `frameMsWithoutFileClosing` gives the times without it; it is left out when that time could not be taken. The Profiler runs throughout, so its cost is part of the times. In an Editor without a window, measure after starting it [with a render thread](cli.md#headless). There `Measure` lets the GPU fall at most one frame behind, because its times cannot be read correctly otherwise.

`mainThread` is what the main thread spent a frame on, as the median over the frames of each lap. It tells what has to get cheaper for the frame to get shorter.

| Field | Meaning |
|---|---|
| `busyMs` | Work of the main thread itself, time without a marker included. |
| `waitRenderThreadMs` | Waiting while the render thread worked. |
| `waitJobsMs` | Waiting while jobs worked and the render thread did not. |
| `waitOtherThreadsMs` | Waiting while only other threads worked. Audio threads do not count. |
| `waitGpuOrOsMs` | Waiting while no thread of the CPU worked. Near 0, a cheaper GPU frame does not shorten the frame. |
| `waitBatchModeMs` | Waiting for the render thread to finish in `PostLateUpdate.BatchModeUpdate`, which only an Editor without a window does. |
| `editorMs` | Work of the Editor, in play mode. |
| `profilerMs` | Work of the Profiler itself. |

`waits` lists the five places with the longest waits, averaged over the frames of the last lap, with the markers other threads ran `meanwhile`. It tells a render thread with too much to do from one that started late. `UnityMCP.WaitForGpu` is a wait `Measure` itself adds in an Editor without a window, to read GPU times correctly.

`worstFrames` is the longest frame of each lap: `frame` is its number within the lap, as passed to `step`, followed by what it was spent on and where it waited. When these are all at the start of a lap, suspect what jumping back made Unity load again, and see whether more `settleFrames` change it.

`host` is what the computer was like during each lap. It tells a slower change from a slower computer.

- `referenceMs`: how long a fixed calculation took. The higher, the slower the processor ran.
- `otherCores`: how many cores other programs kept busy (Windows only), Unity's own shader compilers and other separate processes included.
- `gpuMemoryMB` and `gpuMemoryAllMB`: the GPU memory used by Unity and by all programs together (Windows only). `gpuMemorySizeMB` is the size of the card and `gpuMemoryBudgetMB` what Windows lets Unity use. They are from the start or the end of the lap, whichever left less room. Once the card is full, resources are moved out of it and frames wait for them to come back.

`loggedErrors` is how many errors and exceptions reached the console in each lap, from any thread and from jobs. If there were any, `errorMessages` has the 5 most frequent. Code that throws leaves out the rest of its work, so the frames look faster by that much.

The file also has the path of the project (`project`) and the version of every package (`packages`).

To keep stretches apart, such as standing still and moving, call it once for each with another file. The CLI waits for 120 seconds by default; pass `--wait-timeout` for a longer measurement. In play mode a frame counts once the game has advanced.

## Find what allocates memory

`McpSnippet.Allocations` returns the methods that allocated managed memory, by count (`byCount`) and by size (`byBytes`).

```csharp
var cam = Camera.main;
return await McpSnippet.Allocations(frames: 60, step: i => cam.transform.position = new Vector3(0, 2, i * 0.1f));
```

`callers` in each row is the method that allocated followed by its callers, up to four in all, separated by ` < `. `count` and `bytes` are totals over all frames, and `frames` is how many frames had such an allocation. `collections` and `collectionMs` are the garbage collections in that time and how long they took in all. `collectedIn` breaks them down, longest first, by the thread they ran on (`thread`) and up to four markers around them, innermost first (`markers`).

| Argument | Meaning |
|---|---|
| `frames` | Frames to record, 1 to 300. Defaults to 60. |
| `step` | Called before each frame with its number, from 0. |
| `top` | Rows in each ranking, 1 to 50. Defaults to 10. |
| `timeoutSeconds` | When to give up. Defaults to 600. |

In play mode only what the game allocates is counted. `step` runs in the Editor, so its own allocations are left out.

Recording the callers of every allocation slows the frames down. Measure times separately with `McpSnippet.Measure`.

## Call them from Editor code

Editor code outside `execute_code`, such as a method started with `-executeMethod`, can call `McpSnippet.Measure` and `McpSnippet.Allocations` too, from the main thread.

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

`step` and `beginLap` run, and the task completes, within `EditorApplication.update`. Waiting with `Wait()` or `Result` stops the frames from advancing, so look at `IsCompleted` or use `await`. What follows a `ContinueWith` may run on another thread, so do not call Unity APIs there. A domain reload loses the measurement.

## Cancellation and logs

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
