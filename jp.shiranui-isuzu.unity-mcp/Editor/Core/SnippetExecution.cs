using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using Newtonsoft.Json.Linq;

using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

using UnityMCP.Editor.Handlers;

namespace UnityMCP.Editor.Core
{
    internal sealed class SnippetExecution : IDisposable
    {
        private static readonly AsyncLocal<SnippetExecution> Ambient = new();
        private static readonly List<SnippetExecution> Active = new();

        /// <summary><see cref="Active"/> as an array that is never written to. Null once the list has changed.</summary>
        private static SnippetExecution[] activeSnapshot;
        private static int activeCount;

        private readonly CancellationTokenSource cancellation = new();
        private readonly StringBuilder output = new();
        private string lastLine;
        private int lastLineCount;
        private readonly List<UnityEngine.SceneManagement.Scene> savedScenes = new();
        private Task<object> task;
        private Func<object, JObject> serialize;
        private int cancelRequested;
        private bool disposed;

        public SnippetExecution()
        {
            this.Token = this.cancellation.Token;
            this.Item = McpMainThreadDispatcher.CreateDeferred();
            this.Item.RequestCancellation = this.RequestCancellation;
            Application.logMessageReceived += this.CaptureLog;
            EditorSceneManager.sceneSaving += FlushBeforeSave;
            EditorSceneManager.sceneSaved += this.RecordSave;
        }

        public static SnippetExecution Current
        {
            get => Ambient.Value;
            set => Ambient.Value = value;
        }

        public static int ActiveCount => Volatile.Read(ref activeCount);
        public static event Action Started;
        public CancellationToken Token { get; }
        public McpMainThreadDispatcher.WorkItem Item { get; }
        public string JobId => this.Item.JobId;
        public string Output => (this.output + this.RepeatNote()).TrimEnd();

        public void Observe(Task<object> pending, Func<object, JObject> serializer)
        {
            this.task = pending;
            this.serialize = serializer;
            Active.Add(this);
            activeSnapshot = null;
            Volatile.Write(ref activeCount, Active.Count);
            if (Active.Count == 1)
            {
                EditorApplication.update += Tick;
            }
            Started?.Invoke();
        }

        private bool RequestCancellation()
        {
            if (this.Item.IsCompleted)
            {
                return false;
            }

            // REST cancellation runs on a worker; token callbacks may use Editor APIs.
            Interlocked.Exchange(ref this.cancelRequested, 1);
            return true;
        }

        private void CaptureLog(string message, string stackTrace, LogType type)
        {
            if (ReferenceEquals(Current, this))
            {
                var line = $"[{type}] {message}";
                if (line == this.lastLine)
                {
                    this.lastLineCount++;
                    return;
                }

                if (this.lastLine != null)
                {
                    this.output.AppendLine(this.RepeatNote());
                }

                this.output.Append(line);
                this.lastLine = line;
                this.lastLineCount = 1;
            }
        }

        private string RepeatNote() => this.lastLineCount > 1 ? $" (x{this.lastLineCount})" : "";

        private static void Tick()
        {
            SnippetContext.Pump();
            foreach (var execution in activeSnapshot ??= Active.ToArray())
            {
                if (execution.disposed)
                {
                    continue;
                }

                if (Interlocked.Exchange(ref execution.cancelRequested, 0) != 0)
                {
                    execution.CancelToken();
                }

                if (execution.disposed || !execution.task.IsCompleted)
                {
                    continue;
                }

                // Serialization may touch Unity objects and must run on the Editor thread.
                var previous = Current;
                Current = execution;
                try
                {
                    var value = execution.task.GetAwaiter().GetResult();
                    execution.Item.Complete(execution.serialize(value));
                }
                catch (OperationCanceledException)
                {
                    execution.Item.Fail(new McpToolException("cancelled", "The snippet's wait was cancelled.", 409));
                }
                catch (Exception error)
                {
                    execution.Item.Complete(CodeExecutor.RuntimeError(error, execution.Output));
                }
                finally
                {
                    Current = previous;
                    execution.Dispose();
                }
            }
        }

        /// <summary>Paths of the scenes the snippet saved that hold unsaved changes once its Undo records are written.</summary>
        /// <remarks>
        /// Unity writes what <c>Undo.RecordObject</c> recorded only after the snippet returns, and
        /// writing it dirties the scene again, so a snippet that records, saves and reads
        /// <c>isDirty == false</c> still leaves its scene unsaved.
        /// </remarks>
        public string[] ScenesUnsavedAfterSave()
        {
            if (this.savedScenes.Count == 0)
            {
                return Array.Empty<string>();
            }

            Undo.FlushUndoRecordObjects();
            var unsaved = new List<string>();
            foreach (var scene in this.savedScenes)
            {
                if (scene.IsValid() && scene.isLoaded && scene.isDirty && !unsaved.Contains(scene.path))
                {
                    unsaved.Add(scene.path);
                }
            }

            return unsaved.ToArray();
        }

        // Writes the pending Undo records first, so the file holds them and the scene stays clean after the save.
        private static void FlushBeforeSave(UnityEngine.SceneManagement.Scene scene, string path) => Undo.FlushUndoRecordObjects();

        private void RecordSave(UnityEngine.SceneManagement.Scene scene) => this.savedScenes.Add(scene);

        public static void CancelAll(string reason)
        {
            foreach (var execution in Active.ToArray())
            {
                if (execution.disposed)
                {
                    continue;
                }

                execution.Item.Fail(new McpToolException(
                    ToolCallReplayPolicy.InterruptedCode,
                    reason + " The snippet already started; check its effects before repeating it.", 409));
                execution.CancelToken();
                // Cancellation is cooperative; a later fault still needs an observer after shutdown.
                _ = execution.task.ContinueWith(completed => { _ = completed.Exception; },
                    CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
                execution.Dispose();
            }

            // Let the cancelled snippets unwind now: once none is active, nothing drains their continuations.
            SnippetContext.Drain();
        }

        private void CancelToken()
        {
            try
            {
                this.cancellation.Cancel();
            }
            catch (AggregateException error)
            {
                Debug.LogWarning($"[McpSnippet] A cancellation callback failed: {error.GetBaseException().Message}");
            }
        }

        public void Dispose()
        {
            if (this.disposed)
            {
                return;
            }

            this.disposed = true;
            Application.logMessageReceived -= this.CaptureLog;
            EditorSceneManager.sceneSaving -= FlushBeforeSave;
            EditorSceneManager.sceneSaved -= this.RecordSave;
            this.Item.RequestCancellation = null;
            this.cancellation.Dispose();
            Active.Remove(this);
            activeSnapshot = null;
            Volatile.Write(ref activeCount, Active.Count);
            if (Active.Count == 0)
            {
                EditorApplication.update -= Tick;
            }
        }
    }

    /// <summary>
    /// Where a snippet's awaits resume. Unity's own context does not run posted work in batch mode,
    /// so a snippet waiting on it would never finish there; this one is drained on every Editor update
    /// while a snippet is active.
    /// </summary>
    internal sealed class SnippetContext : SynchronizationContext
    {
        public static readonly SnippetContext Instance = new();
        private static readonly ConcurrentQueue<(SendOrPostCallback callback, object state)> Queue = new();

        public override void Post(SendOrPostCallback d, object state) => Queue.Enqueue((d, state));

        public override void Send(SendOrPostCallback d, object state) => d(state);

        public override SynchronizationContext CreateCopy() => this;

        /// <summary>Pumps until nothing more is posted, bounded so a snippet that keeps posting cannot hang the caller.</summary>
        public static void Drain()
        {
            for (var round = 0; round < 64 && !Queue.IsEmpty; round++)
            {
                Pump();
            }
        }

        public static void Pump()
        {
            // The next await inside the callback captures whatever context is current, so this one must be.
            var previous = Current;
            SetSynchronizationContext(Instance);
            try
            {
                // Work posted while draining waits for the next update, so one update cannot loop forever.
                for (var count = Queue.Count; count > 0 && Queue.TryDequeue(out var work); count--)
                {
                    try
                    {
                        work.callback(work.state);
                    }
                    catch (Exception error)
                    {
                        Debug.LogException(error);
                    }
                }
            }
            finally
            {
                SetSynchronizationContext(previous);
            }
        }
    }
}
