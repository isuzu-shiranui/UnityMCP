using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;
using UnityMCP.Editor.Core;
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
            if (context == null)
            {
                return condition();
            }

            var result = false;
            // Editor update callbacks do not inherit the snippet's AsyncLocal state.
            using (var copy = context.CreateCopy())
            {
                ExecutionContext.Run(copy, _ => result = condition(), null);
            }
            return result;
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
