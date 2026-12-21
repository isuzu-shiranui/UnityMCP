using System;
using System.Collections;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

using UnityMCP.Editor.Core;
using UnityMCP.Editor.Handlers;
using UnityMCP.Editor.Tools;

namespace UnityMCP.Editor.Tests
{
    [TestFixture]
    internal sealed class AsyncCodeExecutorTests
    {
        private const string Probe = "UnityMCP.Editor.Tests.AsyncSnippetProbe";
        private const int FrameBudget = 300;
        private const double MinimumWaitSeconds = 5;
        private McpHttpServer server;
        private McpHttpServer originalServer;

        [SetUp]
        public void SetUp() => AsyncSnippetProbe.Reset();

        [TearDown]
        public void TearDown()
        {
            SnippetExecution.CancelAll("Test teardown.");
            FrameSequencer.CancelAll("Test teardown.");
            SnippetExecution.Current = null;
            if (this.server != null)
            {
                this.server.Dispose(withdrawDescriptor: false);
                McpServiceManager.Instance.RemoveService<McpHttpServer>();
                if (this.originalServer != null)
                {
                    McpServiceManager.Instance.RegisterService(this.originalServer);
                }
            }
        }

        private static JObject Run(string code) => CodeExecutor.Execute(new JObject { ["code"] = code });

        private static McpMainThreadDispatcher.WorkItem Start(string code)
        {
            var result = Run(code);
            Assert.That(result, Is.InstanceOf<DeferredToolResult>(), result.ToString());
            return ((DeferredToolResult)result).Item;
        }

        // A batch-mode Editor can run the whole frame budget in less time than a snippet's Task.Delay,
        // so the wait also lasts a minimum of wall-clock time.
        private static IEnumerator WaitFor(Func<bool> ready)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            for (var frame = 0; (frame < FrameBudget || clock.Elapsed.TotalSeconds < MinimumWaitSeconds) && !ready(); frame++)
            {
                yield return null;
            }
            Assert.That(ready(), Is.True, "The async operation did not settle within the frame budget.");
        }

        [UnityTest]
        public IEnumerator ReturnedTasksAreObservedAndRecursivelyExpanded()
        {
            var item = Start("return new Func<Task<object>>(async () => { await McpSnippet.NextFrame(); return new Func<Task<int>>(async () => { await McpSnippet.Frames(3); return 42; })(); })();");
            yield return WaitFor(() => item.IsCompleted);
            Assert.That(item.Error, Is.Null);
            Assert.That(item.Result["error"], Is.Null, item.Result.ToString());
            Assert.That((int)item.Result["returnValue"], Is.EqualTo(42));
            Assert.That(SnippetExecution.ActiveCount, Is.Zero);
        }

        [UnityTest]
        public IEnumerator AwaitedSnippetCanReturnAnotherPendingTask()
        {
            var item = Start("await McpSnippet.NextFrame(); return Task.FromResult<object>(McpSnippet.Frames(3));");
            yield return WaitFor(() => item.IsCompleted);
            Assert.That(item.Error, Is.Null);
            Assert.That(item.Result["error"], Is.Null, item.Result.ToString());
            Assert.That(SnippetExecution.ActiveCount, Is.Zero);
        }

        [UnityTest]
        public IEnumerator ReturnedTaskFaultHasAnExceptionType()
        {
            var item = Start("return new Func<Task>(async () => { await McpSnippet.NextFrame(); throw new InvalidOperationException(\"returned fault\"); })();");
            yield return WaitFor(() => item.IsCompleted);
            Assert.That(item.Error, Is.Null);
            Assert.That((string)item.Result["note"], Does.Contain("System.InvalidOperationException").And.Contain("returned fault"));
        }

        [UnityTest]
        public IEnumerator ReturnedGenericTaskCancellationProducesANote()
        {
            var item = Start("return new Func<Task<int>>(async () => { await McpSnippet.NextFrame(); throw new OperationCanceledException(); })();");
            yield return WaitFor(() => item.IsCompleted);
            Assert.That(item.Error, Is.Null);
            Assert.That(item.Result["error"], Is.Null);
            Assert.That((string)item.Result["note"], Does.Contain("cancelled"));
            Assert.That(SnippetExecution.ActiveCount, Is.Zero);
        }

        private void InstallServer()
        {
            var replacement = new McpHttpServer();
            McpServiceManager.Instance.TryGetService(out this.originalServer);
            McpServiceManager.Instance.RemoveService<McpHttpServer>();
            this.server = replacement;
            McpServiceManager.Instance.RegisterService(this.server);
        }

        private JObject Cancel(string id, bool mcp)
        {
            Assert.That(this.server.Jobs.TryGet(id, out var entry), Is.True);
            return mcp ? JobTools.Cancel(id) : this.server.CancelJob(entry);
        }

        [TestCase("return 1;", false)]
        [TestCase("Func<Task> f = async () => { await Task.Yield(); }; return 1;", false)]
        [TestCase("Func<Task> f = async delegate { await Task.Yield(); }; return 1;", false)]
        [TestCase("async Task Local() { await Task.Yield(); } return 1;", false)]
        [TestCase("await Task.Yield(); return 1;", true)]
        [TestCase("await foreach (var x in values) { }", true)]
        [TestCase("await foreach (var (x, y) in values) { }", true)]
        [TestCase("await using (var x = resource) { }", true)]
        [TestCase("await using var x = resource;", true)]
        [TestCase("async Task Local() { await using var x = resource; }", false)]
        [TestCase("Func<Task> f = async () => { await foreach (var x in values) { } };", false)]
        public void OnlyAwaitInTheSnippetBodyChangesTheWrapper(string code, bool expected)
        {
            Assert.That(CodeExecutor.HasTopLevelAwait(code), Is.EqualTo(expected));
            Assert.That(CodeExecutor.Wrap(code).Contains("public static async Task<object> Execute()"), Is.EqualTo(expected));
            if (!expected)
            {
                Assert.That(CodeExecutor.Wrap(code), Does.Contain("public static object Execute()"));
            }
        }

        [Test]
        public void AnAsyncSnippetThatCompletesInlineDoesNotBecomeDeferred()
        {
            var result = Run("await Task.CompletedTask; return 42;");
            Assert.That(result, Is.Not.InstanceOf<DeferredToolResult>());
            Assert.That(result["error"], Is.Null, result.ToString());
            Assert.That((int)result["returnValue"], Is.EqualTo(42));
            Assert.That(SnippetExecution.ActiveCount, Is.Zero);
        }

        [UnityTest]
        public IEnumerator ConcurrentSnippetsKeepTheirLogsValuesAndTokensSeparate()
        {
            var a = Start($@"
var token = McpSnippet.Token; {Probe}.Tokens[0] = token;
Debug.Log(""A-before"");
await McpSnippet.Frames(4);
Debug.Log(""A-after"");
return new {{ name = ""A"", tokenMatches = McpSnippet.Token == token }};");
            var b = Start($@"
var token = McpSnippet.Token; {Probe}.Tokens[1] = token;
Debug.Log(""B-before"");
await McpSnippet.NextFrame();
Debug.Log(""B-after"");
return new {{ name = ""B"", tokenMatches = McpSnippet.Token == token }};");
            Debug.Log("outside-both-snippets");
            Assert.That(McpSnippet.Token.CanBeCanceled, Is.False);
            Assert.That(AsyncSnippetProbe.Tokens[0], Is.Not.EqualTo(AsyncSnippetProbe.Tokens[1]));
            Assert.That(AsyncSnippetProbe.Tokens[0].CanBeCanceled, Is.True);
            Assert.That(AsyncSnippetProbe.Tokens[1].CanBeCanceled, Is.True);

            yield return WaitFor(() => a.IsCompleted && b.IsCompleted);
            AssertIsolated(a, "A", "B");
            AssertIsolated(b, "B", "A");
            Assert.That(SnippetExecution.ActiveCount, Is.Zero);
        }

        private static void AssertIsolated(McpMainThreadDispatcher.WorkItem item, string own, string other)
        {
            Assert.That(item.Error, Is.Null);
            Assert.That(item.Result["error"], Is.Null, item.Result.ToString());
            Assert.That((string)item.Result["returnValue"]["name"], Is.EqualTo(own));
            Assert.That((bool)item.Result["returnValue"]["tokenMatches"], Is.True);
            Assert.That((string)item.Result["output"], Does.Contain(own + "-before").And.Contain(own + "-after"));
            Assert.That((string)item.Result["output"], Does.Not.Contain(other + "-").And.Not.Contain("outside-both-snippets"));
        }

        [UnityTest]
        public IEnumerator UntilCallbacksRestoreEachSnippetsExecutionContextOnEveryUpdate()
        {
            string Code(int index, string name) => $@"
var token = McpSnippet.Token; {Probe}.Tokens[{index}] = token;
Debug.Log(""{name}-before"");
await McpSnippet.Until(() => {{
    Debug.Log(""{name}-condition"");
    {Probe}.CallbackTokensMatch[{index}] &= McpSnippet.Token == token;
    {Probe}.Calls[{index}]++;
    return {Probe}.Allow[{index}];
}}, 60);
Debug.Log(""{name}-after"");
return new {{ name = ""{name}"", tokenMatches = McpSnippet.Token == token }};";
            var a = Start(Code(0, "A"));
            var b = Start(Code(1, "B"));
            yield return WaitFor(() => AsyncSnippetProbe.Calls[0] >= 2 && AsyncSnippetProbe.Calls[1] >= 2);
            Assert.That(a.IsCompleted || b.IsCompleted, Is.False);
            AsyncSnippetProbe.Allow[1] = true;
            yield return WaitFor(() => b.IsCompleted);
            Assert.That(a.IsCompleted, Is.False);
            AsyncSnippetProbe.Allow[0] = true;
            yield return WaitFor(() => a.IsCompleted);

            Assert.That(AsyncSnippetProbe.CallbackTokensMatch, Is.All.True);
            AssertIsolated(a, "A", "B");
            AssertIsolated(b, "B", "A");
            Assert.That((string)a.Result["output"], Does.Contain("A-condition"));
            Assert.That((string)b.Result["output"], Does.Contain("B-condition"));
            Assert.That(McpSnippet.Token.CanBeCanceled, Is.False);
        }

        [Test]
        public void UntilRestoresTheCallerContextAfterInvokingTheCondition()
        {
            using var a = new SnippetExecution();
            using var b = new SnippetExecution();
            SnippetExecution.Current = a;
            var wait = McpSnippet.Until(() =>
            {
                Assert.That(McpSnippet.Token, Is.EqualTo(a.Token));
                Debug.Log("A-condition");
                return true;
            }, 60);
            SnippetExecution.Current = b;
            typeof(FrameSequencer).GetMethod("Tick", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, null);
            Assert.That(wait.IsCompleted, Is.True);
            wait.GetAwaiter().GetResult();
            Assert.That(SnippetExecution.Current, Is.SameAs(b));
            Assert.That(a.Output, Does.Contain("A-condition"));
            Assert.That(b.Output, Is.Empty);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void McpAndRestCancellationReportQueuedRunningAndFinishedOutcomes(bool mcp)
        {
            this.InstallServer();
            var dispatcher = new McpMainThreadDispatcher();
            var sideEffects = 0;
            var pending = dispatcher.Submit(() => { sideEffects++; return new JObject(); });
            var id = this.server.Jobs.Track(pending, "execute_code");
            var payload = this.Cancel(id, mcp);
            Assert.That((string)payload["outcome"], Is.EqualTo("cancelled_before_start"));
            Assert.That((bool)payload["cancelled"], Is.True);
            dispatcher.Pump();
            Assert.That(sideEffects, Is.Zero);
            Assert.That((string)this.Cancel(id, mcp)["outcome"], Is.EqualTo("already_finished"));

            var running = McpMainThreadDispatcher.CreateDeferred();
            id = this.server.Jobs.Track(running, "synchronous_work");
            payload = this.Cancel(id, mcp);
            Assert.That((string)payload["outcome"], Is.EqualTo("already_started"));
            Assert.That((bool)payload["cancelled"], Is.False);
            running.Complete(new JObject());
            Assert.That((string)this.Cancel(id, mcp)["outcome"], Is.EqualTo("already_finished"));
        }

        [UnityTest]
        public IEnumerator McpJobCancelRequestsOnlyTheSelectedSnippetsToken() => CancelAsync(mcp: true, catchCancellation: true);

        [UnityTest]
        public IEnumerator RestJobCancelRequestsOnlyTheSelectedSnippetsToken() => CancelAsync(mcp: false, catchCancellation: true);

        [UnityTest]
        public IEnumerator UncaughtHelperCancellationFailsTheJob() => CancelAsync(mcp: true, catchCancellation: false);

        [UnityTest]
        public IEnumerator WorkerCancellationRunsTokenCallbacksOnTheEditorThread()
        {
            this.InstallServer();
            var thread = Thread.CurrentThread.ManagedThreadId;
            var item = Start($@"
using var registration = McpSnippet.Token.Register(() => {Probe}.CancellationThread = System.Threading.Thread.CurrentThread.ManagedThreadId);
await McpSnippet.Until(() => false, 60);");
            var id = this.server.Jobs.Track(item, "execute_code");
            var request = Task.Run(() => this.Cancel(id, mcp: false));
            yield return WaitFor(() => request.IsCompleted && item.IsCompleted);
            Assert.That((string)request.Result["outcome"], Is.EqualTo("cancel_requested"));
            Assert.That(AsyncSnippetProbe.CancellationThread, Is.EqualTo(thread));
            Assert.That(item.Error, Is.InstanceOf<McpToolException>());
        }

        private IEnumerator CancelAsync(bool mcp, bool catchCancellation)
        {
            this.InstallServer();
            var code = $@"
{Probe}.Tokens[0] = McpSnippet.Token; {Probe}.CaptureExecution();
try {{ await McpSnippet.Until(() => false, 60); }}
{(catchCancellation ? "catch (OperationCanceledException) { Debug.Log(\"cancel-caught\"); }" : "")}
finally {{ {Probe}.FinallyCount++; }}
return ""continued-after-cancellation"";";
            var a = Start(code);
            var b = Start($"{Probe}.Tokens[1] = McpSnippet.Token; await McpSnippet.Until(() => {Probe}.Allow[1], 60); return 27;");
            var id = this.server.Jobs.Track(a, "execute_code");
            var reply = this.Cancel(id, mcp);
            Assert.That((string)reply["outcome"], Is.EqualTo("cancel_requested"));
            Assert.That((bool)reply["cancelled"], Is.False);
            yield return WaitFor(() => a.IsCompleted);
            AssertLogUnsubscribed(AsyncSnippetProbe.Execution);

            Assert.That(AsyncSnippetProbe.Tokens[0].IsCancellationRequested, Is.True);
            Assert.That(AsyncSnippetProbe.Tokens[1].IsCancellationRequested, Is.False);
            Assert.That(b.IsCompleted, Is.False);
            Assert.That(AsyncSnippetProbe.FinallyCount, Is.EqualTo(1));
            if (catchCancellation)
            {
                Assert.That(a.Error, Is.Null);
                Assert.That((string)a.Result["returnValue"], Is.EqualTo("continued-after-cancellation"));
                Assert.That((string)a.Result["output"], Does.Contain("cancel-caught"));
            }
            else
            {
                Assert.That(a.Error, Is.InstanceOf<McpToolException>());
                Assert.That(((McpToolException)a.Error).Code, Is.EqualTo("cancelled"));
            }
            Assert.That((string)this.Cancel(id, mcp)["outcome"], Is.EqualTo("already_finished"));
            AsyncSnippetProbe.Allow[1] = true;
            yield return WaitFor(() => b.IsCompleted);
            Assert.That((int)b.Result["returnValue"], Is.EqualTo(27));
            Assert.That(SnippetExecution.ActiveCount, Is.Zero);
        }

        [UnityTest]
        public IEnumerator ReloadDuringSyncWaitFailsWithoutReplaying() => Interrupted(reload: true, hasJob: false);

        [UnityTest]
        public IEnumerator ReloadAfterJobHandoffFailsWithoutReplaying() => Interrupted(reload: true, hasJob: true);

        [UnityTest]
        public IEnumerator ServerStopDuringSyncWaitFailsWithoutReplaying() => Interrupted(reload: false, hasJob: false);

        [UnityTest]
        public IEnumerator ServerStopAfterJobHandoffFailsWithoutReplaying() => Interrupted(reload: false, hasJob: true);

        private IEnumerator Interrupted(bool reload, bool hasJob)
        {
            this.InstallServer();
            var dispatcher = new McpMainThreadDispatcher();
            var jobs = new McpJobRegistry();
            var catalog = ToolCatalog.BuildFromTypes(new[] { typeof(EditorTools) });
            Assert.That(catalog.TryGet("execute_code", out var tool), Is.True);
            var runner = new ToolCallRunner(dispatcher, jobs, () => hasJob ? 0 : 60_000);
            var code = $@"
{Probe}.SideEffects++; {Probe}.CaptureExecution();
try {{ await McpSnippet.Until(() => false, 60); }}
finally {{ {Probe}.FinallyCount++; }}
return 1;";
            var call = Task.Run(() => runner.Run(tool, new JObject { ["code"] = code }));
            yield return WaitFor(() => dispatcher.PendingCount > 0);
            dispatcher.Pump();
            var item = AsyncSnippetProbe.Execution.Item;
            Task<bool> jobWait = null;
            McpJobRegistry.JobEntry job = null;
            if (hasJob)
            {
                yield return WaitFor(() => call.IsCompleted);
                Assert.That(call.Result.State, Is.EqualTo(ToolCallOutcome.Kind.Running));
                Assert.That(jobs.TryGet(call.Result.JobId, out job), Is.True);
                Assert.That(job.Item, Is.SameAs(item));
                Assert.That(AsyncSnippetProbe.Execution.JobId, Is.EqualTo(call.Result.JobId));
                jobWait = Task.Run(() => job.WaitForEnd(60_000));
            }
            else
            {
                Assert.That(call.IsCompleted, Is.False);
            }

            if (reload)
            {
                McpEditorInitializer.PrepareForAssemblyReload();
            }
            else
            {
                this.server.Stop(withdrawDescriptor: false);
            }

            yield return WaitFor(() => hasJob ? jobWait.IsCompleted : call.IsCompleted);
            Assert.That(item.IsCompleted, Is.True);
            var error = item.Error as McpToolException;
            Assert.That(error, Is.Not.Null);
            Assert.That(error.Code, Is.EqualTo("execution_interrupted"));
            Assert.That(error.HttpStatus, Is.EqualTo(409));
            Assert.That(error.Message, Does.Contain(reload ? "Domain reload" : "server stopped"));
            if (hasJob)
            {
                Assert.That(jobWait.Result, Is.True);
                Assert.That(job.Status, Is.EqualTo("failed"));
                Assert.That((string)job.ToDetailJson()["errorCode"], Is.EqualTo(error.Code));
            }
            else
            {
                Assert.That(call.Result.State, Is.EqualTo(ToolCallOutcome.Kind.Failed));
                Assert.That(call.Result.Error, Is.SameAs(error));
            }

            // This is the same replay decision compiled into the CLI's original-call loop.
            if (ToolCallReplayPolicy.CanReplay(error.Code, hasJob))
            {
                Run(code);
            }
            yield return WaitFor(() => AsyncSnippetProbe.FinallyCount == 1);
            Assert.That(AsyncSnippetProbe.SideEffects, Is.EqualTo(1));
            Assert.That(AsyncSnippetProbe.Execution.Token.IsCancellationRequested, Is.True);
            Assert.That(item.Error, Is.SameAs(error), "A late continuation must not overwrite the interruption.");
            Assert.That(SnippetExecution.ActiveCount, Is.Zero);
            Assert.That(FrameSequencer.ActiveCount, Is.Zero);
            AssertLogUnsubscribed(AsyncSnippetProbe.Execution);
        }

        [TestCase(false, "server_stopped", true)]
        [TestCase(true, "server_stopped", false)]
        [TestCase(false, "execution_interrupted", false)]
        [TestCase(true, "execution_interrupted", false)]
        [TestCase(false, "ECONNREFUSED", true)]
        [TestCase(true, "ECONNREFUSED", false)]
        [TestCase(false, "ECONNTIMEOUT", true)]
        [TestCase(false, "ETIMEDOUT", false)]
        [TestCase(false, "non_json", false)]
        public void ReplayRequiresEvidenceThatTheOriginalCallDidNotStart(bool hasJob, string code, bool expected)
        {
            Assert.That(ToolCallReplayPolicy.CanReplay(code, hasJob), Is.EqualTo(expected));
        }

        [UnityTest]
        public IEnumerator FramesWaitsForAtLeastTheRequestedNumberOfEditorUpdates()
        {
            var ticks = 0;
            EditorApplication.CallbackFunction count = () => ticks++;
            EditorApplication.update += count;
            try
            {
                var item = Start("await McpSnippet.Frames(8); return 8;");
                yield return WaitFor(() => item.IsCompleted);
                Assert.That(ticks, Is.GreaterThanOrEqualTo(8));
                Assert.That((int)item.Result["returnValue"], Is.EqualTo(8));
            }
            finally
            {
                EditorApplication.update -= count;
            }
        }

        [UnityTest]
        public IEnumerator ContinuationsDoNotDependOnTheCallersSynchronizationContext()
        {
            var previous = SynchronizationContext.Current;
            var caller = new NonPumpingContext();
            McpMainThreadDispatcher.WorkItem item;
            try
            {
                SynchronizationContext.SetSynchronizationContext(caller);
                item = Start("await Task.Yield(); await McpSnippet.NextFrame(); return 42;");
                Assert.That(SynchronizationContext.Current, Is.SameAs(caller));
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(previous);
            }

            yield return WaitFor(() => item.IsCompleted);
            Assert.That(item.Error, Is.Null);
            Assert.That((int)item.Result["returnValue"], Is.EqualTo(42));
            Assert.That(caller.Posts, Is.Zero);
        }

        private sealed class NonPumpingContext : SynchronizationContext
        {
            public int Posts { get; private set; }
            public override void Post(SendOrPostCallback callback, object state) => this.Posts++;
        }

        [UnityTest]
        public IEnumerator ContinuationsAndReturnValueSerializationRunOnTheEditorThread()
        {
            var thread = Thread.CurrentThread.ManagedThreadId;
            var item = Start($"await Task.Delay(10); {Probe}.ContinuationThread = System.Threading.Thread.CurrentThread.ManagedThreadId; return new {Probe}.SerializedValue();");
            yield return WaitFor(() => item.IsCompleted);
            Assert.That(item.Error, Is.Null);
            Assert.That((int)item.Result["returnValue"]["thread"], Is.EqualTo(thread));
            Assert.That(AsyncSnippetProbe.ContinuationThread, Is.EqualTo(thread));
        }

        [UnityTest]
        public IEnumerator UntilReportsConditionExceptionsAndTimeouts()
        {
            var thrown = Start("await McpSnippet.Until(() => throw new InvalidOperationException(\"condition failed\"), 60);");
            var timedOut = Start("await McpSnippet.Until(() => false, 0.001);");
            yield return WaitFor(() => thrown.IsCompleted && timedOut.IsCompleted);
            Assert.That((string)thrown.Result["error"], Does.Contain("condition failed"));
            Assert.That((string)timedOut.Result["error"], Does.Contain("timed out"));
            Assert.That(SnippetExecution.ActiveCount, Is.Zero);
        }

        [UnityTest]
        public IEnumerator LogHandlersAreRemovedAfterSuccessAndFailure()
        {
            var success = Start($"{Probe}.CaptureExecution(); await McpSnippet.NextFrame(); Debug.Log(\"finished\"); return 7;");
            var execution = AsyncSnippetProbe.Execution;
            yield return WaitFor(() => success.IsCompleted);
            AssertLogUnsubscribed(execution);
            var failure = Start($"{Probe}.CaptureExecution(); await McpSnippet.NextFrame(); Debug.Log(\"before-failure\"); throw new Exception(\"failed\");");
            execution = AsyncSnippetProbe.Execution;
            yield return WaitFor(() => failure.IsCompleted);
            Assert.That((string)failure.Result["error"], Does.Contain("failed"));
            Assert.That((string)failure.Result["output"], Does.Contain("before-failure"));
            AssertLogUnsubscribed(execution);
        }

        private static void AssertLogUnsubscribed(SnippetExecution execution)
        {
            var before = execution.Output;
            var previous = SnippetExecution.Current;
            try
            {
                SnippetExecution.Current = execution;
                Debug.Log("after-execution-ended");
            }
            finally
            {
                SnippetExecution.Current = previous;
            }
            Assert.That(execution.Output, Is.EqualTo(before));
        }

        [UnityTest]
        public IEnumerator FramesAllowsUpdatedCameraOutputToBeRead()
        {
            // Assume.That would mark the test inconclusive, which the batch-mode runner reports as a
            // non-zero exit code; Ignore counts as skipped.
            if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
            {
                Assert.Ignore("Cameras do not render without a graphics device (-nographics).");
            }

            if (UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline != null)
            {
                Assert.Ignore("This camera probe requires the built-in render pipeline.");
            }

            var go = new GameObject("AsyncSnippetCamera") { hideFlags = HideFlags.HideAndDontSave };
            var scene = UnityEditor.SceneManagement.EditorSceneManager.NewPreviewScene();
            UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(go, scene);
            var camera = go.AddComponent<Camera>();
            var target = new RenderTexture(8, 8, 16);
            camera.enabled = false;
            camera.scene = scene;
            camera.cameraType = CameraType.Preview;
            camera.renderingPath = RenderingPath.Forward;
            camera.cullingMask = 0;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = Color.black;
            camera.targetTexture = target;
            AsyncSnippetProbe.Camera = camera;
            // The update in progress may still call this after the test removed it and destroyed the camera.
            EditorApplication.CallbackFunction render = () =>
            {
                if (camera != null)
                {
                    camera.Render();
                }
            };
            try
            {
                camera.Render();
                Assert.That(AsyncSnippetProbe.ReadPixel().r, Is.LessThan(0.05f));
                EditorApplication.update += render;
                var item = Start($"{Probe}.Camera.backgroundColor = Color.red; await McpSnippet.Frames(8); return {Probe}.ReadPixel();");
                yield return WaitFor(() => item.IsCompleted);
                Assert.That(item.Error, Is.Null);
                Assert.That(item.Result["error"], Is.Null, item.Result.ToString());
                Assert.That((float)item.Result["returnValue"]["r"], Is.GreaterThan(0.95f));
                Assert.That((float)item.Result["returnValue"]["g"], Is.LessThan(0.05f));
                Assert.That((float)item.Result["returnValue"]["b"], Is.LessThan(0.05f));
            }
            finally
            {
                EditorApplication.update -= render;
                AsyncSnippetProbe.Camera = null;
                camera.targetTexture = null;
                UnityEngine.Object.DestroyImmediate(target);
                UnityEngine.Object.DestroyImmediate(go);
                UnityEditor.SceneManagement.EditorSceneManager.ClosePreviewScene(scene);
            }
        }

        [UnityTest]
        public IEnumerator AwaitForeachAndAwaitUsingCompileAndRun()
        {
            var item = Start($@"
await using var resource = new {Probe}.AsyncResource();
await foreach (var value in new {Probe}.AsyncValues()) {{ {Probe}.SideEffects += value; }}
return {Probe}.SideEffects;");
            yield return WaitFor(() => item.IsCompleted);
            Assert.That(item.Error, Is.Null);
            Assert.That(item.Result["error"], Is.Null, item.Result.ToString());
            Assert.That((int)item.Result["returnValue"], Is.EqualTo(3));
            Assert.That(AsyncSnippetProbe.FinallyCount, Is.EqualTo(1));
        }

        [UnityTest]
        public IEnumerator InternalArgsExecutionAlsoCarriesDeferredResults()
        {
            var result = CodeExecutor.Execute("await McpSnippet.NextFrame(); return args[\"value\"].Value<int>();",
                new JObject { ["value"] = 42 });
            Assert.That(result, Is.InstanceOf<DeferredToolResult>(), result.ToString());
            var item = ((DeferredToolResult)result).Item;
            yield return WaitFor(() => item.IsCompleted);
            Assert.That(item.Error, Is.Null);
            Assert.That((int)item.Result["returnValue"], Is.EqualTo(42));
        }
    }

    public static class AsyncSnippetProbe
    {
        public static CancellationToken[] Tokens;
        public static bool[] CallbackTokensMatch;
        public static bool[] Allow;
        public static int[] Calls;
        public static int SideEffects;
        public static int FinallyCount;
        public static int ContinuationThread;
        public static int CancellationThread;
        public static Camera Camera;
        internal static SnippetExecution Execution;

        public static void Reset()
        {
            Tokens = new CancellationToken[2];
            CallbackTokensMatch = new[] { true, true };
            Allow = new bool[2];
            Calls = new int[2];
            SideEffects = FinallyCount = ContinuationThread = CancellationThread = 0;
            Execution = null;
            Camera = null;
        }

        public static void CaptureExecution() => Execution = SnippetExecution.Current;

        public static Color ReadPixel()
        {
            var previous = RenderTexture.active;
            var texture = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            try
            {
                RenderTexture.active = Camera.targetTexture;
                texture.ReadPixels(new Rect(0, 0, 1, 1), 0, 0);
                texture.Apply();
                return texture.GetPixel(0, 0);
            }
            finally
            {
                RenderTexture.active = previous;
                UnityEngine.Object.DestroyImmediate(texture);
            }
        }

        public sealed class SerializedValue
        {
            public int Thread => System.Threading.Thread.CurrentThread.ManagedThreadId;
        }

        public sealed class AsyncResource
        {
            public async Task DisposeAsync()
            {
                await McpSnippet.NextFrame();
                FinallyCount++;
            }
        }

        public sealed class AsyncValues
        {
            public Enumerator GetAsyncEnumerator() => new();

            public sealed class Enumerator
            {
                public int Current { get; private set; }
                public async Task<bool> MoveNextAsync()
                {
                    await McpSnippet.NextFrame();
                    return ++this.Current <= 2;
                }
            }
        }
    }
}
