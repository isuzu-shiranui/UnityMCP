using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;
using UnityMCP.Editor.Core;
using UnityMCP.Editor.Handlers;
using Object = UnityEngine.Object;

namespace UnityMCP.Editor
{
    public static class McpSnippet
    {
        public static CancellationToken Token => SnippetExecution.Current?.Token ?? CancellationToken.None;

        /// <summary>Waits for one Editor update; rendering may need further updates.</summary>
        public static Task NextFrame() => Frames(1);

        public static Task Frames(int count)
        {
            if (count < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(count));
            }

            return Wait(count, null, 0);
        }

        public static Task Until(Func<bool> condition, double timeoutSeconds)
        {
            if (condition == null)
            {
                throw new ArgumentNullException(nameof(condition));
            }

            if (double.IsNaN(timeoutSeconds) || double.IsInfinity(timeoutSeconds) || timeoutSeconds <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(timeoutSeconds));
            }

            return Wait(0, condition, timeoutSeconds);
        }

        /// <summary>
        /// Measures the same frames several times over with the Profiler and saves the cost of every
        /// marker in each lap, for <c>isuzu-unity-cli profile-diff</c> to compare with another file.
        /// </summary>
        /// <param name="savePath">JSON file to write, relative to the project.</param>
        /// <param name="frames">Frames in a lap, 1 to 300.</param>
        /// <param name="laps">How many times to measure, 1 to 20. The spread between laps is the noise.</param>
        /// <param name="step">
        /// Called before each frame with its number within the lap, to move a camera along a path.
        /// It is also called with 0 a few frames before each lap, for the scene to settle there.
        /// </param>
        /// <param name="deltaTime">Seconds of game time per frame, so that every lap shows the same; 0 leaves time alone.</param>
        /// <param name="timeoutSeconds">When to give up, such as when the game stops advancing.</param>
        /// <param name="beginLap">Called with the number of each lap before its settling frames, to put the scene back to where it started.</param>
        /// <param name="settleFrames">Frames to run before each lap without measuring them, 0 to 3600.</param>
        /// <param name="warmupLaps">
        /// Laps to run first without measuring them, 0 to 20, for caches to fill. <paramref name="beginLap"/>
        /// gets numbers below zero for them, ending with -1.
        /// </param>
        /// <remarks>
        /// Editor code outside a snippet may call it too, from the main thread. The callbacks run and
        /// the task completes within <c>EditorApplication.update</c>, so do not block on the task.
        /// </remarks>
        public static Task<JObject> Measure(
            string savePath, int frames = 120, int laps = 3, Action<int> step = null, float deltaTime = 0, double timeoutSeconds = 600,
            Action<int> beginLap = null, int settleFrames = 5, int warmupLaps = 0)
        {
            if (string.IsNullOrWhiteSpace(savePath))
            {
                throw new ArgumentException("Name the JSON file to save the measurement in.", nameof(savePath));
            }

            if (frames < 1 || frames > LapMeasurement.MaxFrames)
            {
                throw new ArgumentOutOfRangeException(nameof(frames), $"A lap takes 1 to {LapMeasurement.MaxFrames} frames.");
            }

            if (laps < 1 || laps > LapMeasurement.MaxLaps)
            {
                throw new ArgumentOutOfRangeException(nameof(laps), $"A measurement takes 1 to {LapMeasurement.MaxLaps} laps.");
            }

            if (!(deltaTime >= 0 && deltaTime <= 1))
            {
                throw new ArgumentOutOfRangeException(nameof(deltaTime), "A frame takes 0 to 1 second.");
            }

            if (!(timeoutSeconds > 0) || double.IsInfinity(timeoutSeconds))
            {
                throw new ArgumentOutOfRangeException(nameof(timeoutSeconds));
            }

            if (settleFrames < 0 || settleFrames > LapMeasurement.MaxSettleFrames)
            {
                throw new ArgumentOutOfRangeException(nameof(settleFrames), $"A lap settles for 0 to {LapMeasurement.MaxSettleFrames} frames.");
            }

            if (warmupLaps < 0 || warmupLaps > LapMeasurement.MaxWarmupLaps)
            {
                throw new ArgumentOutOfRangeException(nameof(warmupLaps), $"A measurement warms up for 0 to {LapMeasurement.MaxWarmupLaps} laps.");
            }

            return Drive(
                nameof(Measure), timeoutSeconds,
                call => LapMeasurement.Run(
                    Path.GetFullPath(savePath), frames, laps,
                    step == null ? null : i => call(() => step(i)), deltaTime,
                    beginLap == null ? null : lap => call(() => beginLap(lap)), settleFrames, warmupLaps));
        }

        /// <summary>
        /// Finds the methods that allocate managed memory, by recording the call stack of every
        /// allocation. That slows the frames down, so their times say nothing.
        /// </summary>
        /// <param name="frames">Frames to record, 1 to 300.</param>
        /// <param name="step">Called before each frame with its number, to move a camera along a path.</param>
        /// <param name="top">Rows in each of the two rankings, 1 to 50.</param>
        /// <param name="timeoutSeconds">When to give up, such as when the game stops advancing.</param>
        /// <remarks>Editor code outside a snippet may call it too; see <see cref="Measure"/>.</remarks>
        public static Task<JObject> Allocations(int frames = 60, Action<int> step = null, int top = 10, double timeoutSeconds = 600)
        {
            if (frames < 1 || frames > AllocationRanking.MaxFrames)
            {
                throw new ArgumentOutOfRangeException(nameof(frames), $"A recording takes 1 to {AllocationRanking.MaxFrames} frames.");
            }

            if (top < 1 || top > AllocationRanking.MaxTop)
            {
                throw new ArgumentOutOfRangeException(nameof(top), $"A ranking takes 1 to {AllocationRanking.MaxTop} rows.");
            }

            if (!(timeoutSeconds > 0) || double.IsInfinity(timeoutSeconds))
            {
                throw new ArgumentOutOfRangeException(nameof(timeoutSeconds));
            }

            return Drive(
                nameof(Allocations), timeoutSeconds,
                call => AllocationRanking.Run(frames, step == null ? null : i => call(() => step(i)), top));
        }

        /// <summary>Runs a recording frame by frame until it has a reply, it fails or the snippet is cancelled.</summary>
        /// <param name="start">Makes the recording, given how to call back into the snippet.</param>
        private static Task<JObject> Drive(string helper, double timeoutSeconds, Func<Action<Action>, IEnumerator<FrameStep>> start)
        {
            var token = Token;
            token.ThrowIfCancellationRequested();

            var completion = new TaskCompletionSource<JObject>(TaskCreationOptions.RunContinuationsAsynchronously);
            var context = ExecutionContext.Capture();
            var deadline = EditorApplication.timeSinceStartup + timeoutSeconds;
            var measurement = start(callback => Within(context, callback));

            IEnumerator<FrameStep> Steps()
            {
                try
                {
                    while (true)
                    {
                        JObject report = null;
                        Exception failure = null;

                        try
                        {
                            token.ThrowIfCancellationRequested();

                            if (EditorApplication.timeSinceStartup >= deadline)
                            {
                                throw new TimeoutException($"McpSnippet.{helper} did not finish within {timeoutSeconds} seconds.");
                            }

                            measurement.MoveNext();
                            report = measurement.Current.Result;
                        }
                        catch (Exception error)
                        {
                            failure = error;
                        }

                        if (report == null && failure == null)
                        {
                            yield return FrameStep.Wait();
                            continue;
                        }

                        // Before the snippet goes on, so that it finds time and the Profiler as it left them.
                        measurement.Dispose();

                        if (failure is OperationCanceledException)
                        {
                            completion.TrySetCanceled(token);
                        }
                        else if (failure != null)
                        {
                            completion.TrySetException(failure);
                        }
                        else
                        {
                            completion.TrySetResult(report);
                        }

                        yield return FrameStep.Done(null);
                        yield break;
                    }
                }
                finally
                {
                    measurement.Dispose();
                    completion.TrySetException(new InvalidOperationException("The measurement was interrupted."));
                }
            }

            FrameSequencer.Run(Steps(), "execute_code_measure");
            return completion.Task;
        }

        private static Task Wait(int frames, Func<bool> condition, double timeoutSeconds)
        {
            var execution = SnippetExecution.Current
                ?? throw new InvalidOperationException("Frame waits must be called from an execute_code snippet.");
            var token = execution.Token;
            token.ThrowIfCancellationRequested();
            if (condition == null && frames == 0)
            {
                return Task.CompletedTask;
            }

            var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var context = ExecutionContext.Capture();
            var deadline = EditorApplication.timeSinceStartup + timeoutSeconds;
            var registration = token.Register(() => completion.TrySetCanceled(token));

            IEnumerator<FrameStep> Steps()
            {
                try
                {
                    while (!completion.Task.IsCompleted)
                    {
                        try
                        {
                            token.ThrowIfCancellationRequested();
                            var done = condition == null ? --frames <= 0 : Evaluate(condition, context);
                            if (done)
                            {
                                completion.TrySetResult(true);
                            }
                            else if (condition != null && EditorApplication.timeSinceStartup >= deadline)
                            {
                                completion.TrySetException(new TimeoutException("McpSnippet.Until timed out."));
                            }
                        }
                        catch (OperationCanceledException)
                        {
                            completion.TrySetCanceled(token);
                        }
                        catch (Exception error)
                        {
                            completion.TrySetException(error);
                        }

                        if (completion.Task.IsCompleted)
                        {
                            yield return FrameStep.Done(null);
                            yield break;
                        }

                        RequestUpdate();
                        yield return FrameStep.Wait();
                    }
                }
                finally
                {
                    registration.Dispose();
                    completion.TrySetException(new InvalidOperationException("The Editor frame wait was interrupted."));
                }
            }

            FrameSequencer.Run(Steps(), "execute_code_wait");
            RequestUpdate();
            return completion.Task;
        }

        private static bool Evaluate(Func<bool> condition, ExecutionContext context)
        {
            var result = false;
            Within(context, () => result = condition());
            return result;
        }

        /// <summary>Runs a callback of the snippet with the snippet's AsyncLocal state, which Editor update callbacks do not inherit.</summary>
        private static void Within(ExecutionContext context, Action callback)
        {
            if (context == null)
            {
                callback();
                return;
            }

            using var copy = context.CreateCopy();
            ExecutionContext.Run(copy, _ => callback(), null);
        }

        private static void RequestUpdate()
        {
            EditorApplication.QueuePlayerLoopUpdate();
            InternalEditorUtility.RepaintAllViews();
        }

        public static string PathOf(GameObject go) => Tools.ObjectResolve.PathOf(go);
        public static GameObject Find(string path) => Tools.ObjectResolve.Object(path, null);
        public static string IdOf(Object obj) => obj == null ? null : Core.EntityIdCompat.IdOf(obj).ToString(CultureInfo.InvariantCulture);
        public static T[] All<T>(bool includeInactive = false) where T : Object
        {
            var inactive = includeInactive ? FindObjectsInactive.Include : FindObjectsInactive.Exclude;
#if UNITY_6000_5_OR_NEWER
            return Object.FindObjectsByType<T>(inactive);
#else
            return Object.FindObjectsByType<T>(inactive, FindObjectsSortMode.None);
#endif
        }
    }
}
