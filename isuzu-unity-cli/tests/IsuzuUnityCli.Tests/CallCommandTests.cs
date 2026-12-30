using IsuzuUnityCli.Cli;
using IsuzuUnityCli.Commands;
using IsuzuUnityCli.Discovery;
using IsuzuUnityCli.Http;
using IsuzuUnityCli.Tests.Fakes;
using Xunit;

namespace IsuzuUnityCli.Tests;

[Collection("environment")]
public sealed class CallCommandTests
{
    private static (CommandContext Context, StringWriter Out, StringWriter Err) Context(FakeUnityServer server)
    {
        var output = new StringWriter();
        var error = new StringWriter();

        var context = new CommandContext
        {
            Out = output,
            Err = error,
            ReadDescriptors = () => new List<InstanceDescriptor> { server.Descriptor() },
            WorkingDirectory = Path.GetTempPath(),
            Client = new UnityHttpClient(new RetryOptions
            {
                InitialBackoffMs = 10,
                MaxBackoffMs = 50,
                BudgetMs = 3000,
                PerAttemptTimeoutMs = 3000,
            }),
        };

        return (context, output, error);
    }

    private static Task<int> Call(CommandContext context, params string[] argv)
    {
        return CallCommand.Run(ArgParser.Parse(["call", .. argv]), context, pollIntervalMs: 5);
    }

    /// <summary>
    /// Entering play mode returns once the Editor is playing, and the reload in between is waited out.
    /// </summary>
    /// <remarks>
    /// The deferred answer sent the caller back to ask again, and a caller that stepped straight
    /// away was told play mode had not started.
    /// </remarks>
    [Fact]
    public async Task PlayReturnsTheStatusOnceTheEditorIsPlaying()
    {
        using var server = new FakeUnityServer()
            .Enqueue(200, """{"status":"success","result":{"deferred":true,"action":"play","paused":true}}""")
            .Enqueue(200, """{"status":"success","result":{"isPlaying":false,"isPaused":true,"pending":"play","refused":null}}""")
            .EnqueueDrop()
            .Enqueue(200, """{"status":"success","result":{"isPlaying":true,"isPaused":true,"pending":null,"refused":null}}""");
        var (context, output, _) = Context(server);

        Assert.Equal(0, await Call(context, "play_mode_play", "--paused"));
        Assert.Contains("\"isPlaying\":true", output.ToString());
        Assert.DoesNotContain("deferred", output.ToString());
        Assert.Equal("/tools/play_mode_play", server.Requests[0].Path);
        Assert.All(server.Requests.Skip(1), request => Assert.Equal("/tools/play_mode_status", request.Path));
    }

    /// <summary>A refusal ends the wait at once and reaches the shell as a failure.</summary>
    /// <remarks>Unity says nothing when compile errors keep it out of play mode, so a wait would run to its end.</remarks>
    [Fact]
    public async Task PlayThatTheEditorRefusedFailsWithTheReason()
    {
        using var server = new FakeUnityServer()
            .Enqueue(200, """{"status":"success","result":{"deferred":true,"action":"play"}}""")
            .Enqueue(200, """{"status":"success","result":{"isPlaying":false,"pending":null,"refused":{"action":"play","reason":"There are compile errors."}}}""");
        var (context, _, error) = Context(server);

        Assert.Equal(1, await Call(context, "play_mode_play"));
        Assert.Contains("play_refused", error.ToString());
        Assert.Contains("compile errors", error.ToString());
        Assert.Equal(2, server.Requests.Count);
    }

    [Fact]
    public async Task PlayStillChangingWhenTheWaitRunsOutExitsFour()
    {
        using var server = new FakeUnityServer()
            .Enqueue(200, """{"status":"success","result":{"deferred":true,"action":"play"}}""");
        server.Default(200, """{"status":"success","result":{"isPlaying":false,"pending":"play"}}""");
        var (context, _, error) = Context(server);

        Assert.Equal(4, await Call(context, "play_mode_play", "--wait-timeout", "0.2"));
        Assert.Contains("had not finished", error.ToString());
    }

    /// <summary>A call that became a job prints the job's result, as if it had answered in time.</summary>
    [Fact]
    public async Task AJobIsFollowedToItsResult()
    {
        using var server = new FakeUnityServer()
            .Enqueue(200, """{"status":"success","result":{"state":"running","jobId":"j1","message":"Still running on the Editor main thread"}}""")
            .Enqueue(200, """{"status":"success","result":{"id":"j1","status":"running"}}""")
            .Enqueue(200, """{"status":"success","result":{"id":"j1","status":"completed","result":{"passed":3}}}""");
        var (context, output, _) = Context(server);

        Assert.Equal(0, await Call(context, "test_run", "--mode", "edit"));
        Assert.Equal("{\"passed\":3}", output.ToString().Trim());
        Assert.Equal("/jobs/j1", server.Requests[^1].Path);
    }

    /// <summary>
    /// A stall says nothing while the wait may still succeed, and a question that comes after one is still heard.
    /// </summary>
    [Fact]
    public async Task OnlyADialogThatNeedsAnAnswerIsReportedWhileAJobRuns()
    {
        using var server = new FakeUnityServer()
            .Enqueue(200, """{"status":"success","result":{"state":"running","jobId":"j1"}}""")
            .Enqueue(200, """{"status":"success","result":{"id":"j1","status":"running","message":"The Editor main thread has not run for 6 s; it may be importing."}}""")
            .Enqueue(200, """{"status":"success","result":{"id":"j1","status":"running","message":"The Editor is showing a dialog \"Save?\". Nothing proceeds until it is answered; use editor_dialog_press or answer it in the Editor."}}""")
            .Enqueue(200, """{"status":"success","result":{"id":"j1","status":"running","message":"The Editor is showing a dialog \"Save?\". Nothing proceeds until it is answered; use editor_dialog_press or answer it in the Editor."}}""")
            .Enqueue(200, """{"status":"success","result":{"id":"j1","status":"completed","result":1}}""");
        var (context, _, error) = Context(server);

        Assert.Equal(0, await Call(context, "test_run"));
        Assert.DoesNotContain("has not run", error.ToString());
        Assert.Single(error.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries));
        Assert.Contains("Save?", error.ToString());
    }

    [Theory]
    [InlineData("""{"returnValue":"a \"b\"\nc"}""", "a \"b\"\nc")]
    [InlineData("""{"returnValue":{"n":3}}""", "{\"n\":3}")]
    [InlineData("""{"returnValue":false}""", "false")]
    [InlineData("""{}""", "")]
    public async Task BarePrintsOnlyTheReturnedValue(string result, string expected)
    {
        using var server = new FakeUnityServer()
            .Enqueue(200, "{\"status\":\"success\",\"result\":" + result + "}");
        var (context, output, error) = Context(server);

        Assert.Equal(0, await Call(context, "execute_code", "--code", "return 1;", "--bare"));
        Assert.Equal(expected, output.ToString().ReplaceLineEndings("\n").TrimEnd('\n'));
        Assert.Equal("", error.ToString());
        Assert.DoesNotContain("bare", server.Requests[0].Body);
    }

    [Fact]
    public async Task BareSendsWhatElseTheSnippetReportedToStderr()
    {
        using var server = new FakeUnityServer()
            .Enqueue(200, """{"status":"success","result":{"state":"running","jobId":"j1"}}""")
            .Enqueue(200, """{"status":"success","result":{"id":"j1","status":"completed","result":{"output":"hello","returnValue":"ok"}}}""");
        var (context, output, error) = Context(server);

        Assert.Equal(0, await Call(context, "execute_code", "--code", "return 1;", "--bare"));
        Assert.Equal("ok", output.ToString().Trim());
        Assert.Contains("\"output\":\"hello\"", error.ToString());
    }

    [Fact]
    public async Task BareLeavesStdoutEmptyWhenTheSnippetFails()
    {
        using var server = new FakeUnityServer()
            .Enqueue(400, """{"status":"error","error":{"code":"invalid_params","message":"Compilation failed"}}""");
        var (context, output, error) = Context(server);

        Assert.Equal(1, await Program.Run(["call", "execute_code", "--code", "nope", "--bare"], context));
        Assert.Equal("", output.ToString());
        Assert.Contains("error [invalid_params]", error.ToString());
    }

    [Theory]
    [InlineData("scene_save", "--bare")]
    [InlineData("execute_code", "--bare", "--raw")]
    [InlineData("execute_code", "--bare", "--no-wait")]
    public async Task BareIsRefusedWhereItHasNoMeaning(params string[] argv)
    {
        using var server = new FakeUnityServer();
        var (context, _, _) = Context(server);

        var thrown = await Assert.ThrowsAsync<CliException>(() => Call(context, argv));

        Assert.Equal(2, thrown.ExitCode);
        Assert.Empty(server.Requests);
    }

    private static string CompiledAt(string? at) =>
        $$$"""{"status":"success","result":{"isCompiling":false,"isUpdating":false,"completedAt":{{{(at is null ? "null" : $"\"{at}\"")}}},"succeeded":true}}""";

    [Fact]
    public async Task ARefreshThatCompilesNothingAnswersAtOnce()
    {
        using var server = new FakeUnityServer()
            .Enqueue(200, CompiledAt("before"))
            .Enqueue(200, """{"status":"success","result":{"refreshed":true,"compiling":false}}""");
        var (context, output, _) = Context(server);

        Assert.Equal(0, await Call(context, "asset_refresh"));
        Assert.Contains("\"refreshed\":true", output.ToString());
        Assert.Equal(["/tools/compile_status", "/tools/asset_refresh"], server.Requests.Select(request => request.Path));
    }

    [Fact]
    public async Task ARefreshWaitsOutTheCompileAndTheReloadItStarted()
    {
        using var server = new FakeUnityServer()
            .Enqueue(200, CompiledAt("before"))
            .Enqueue(200, """{"status":"success","result":{"refreshed":true,"compiling":true}}""")
            .Enqueue(200, """{"status":"success","result":{"isCompiling":true,"isUpdating":false,"completedAt":null}}""")
            .EnqueueDrop()
            .Enqueue(200, """{"status":"success","result":{"isCompiling":false,"isUpdating":false,"completedAt":"t","succeeded":true,"errorCount":0}}""");
        var (context, output, _) = Context(server);

        Assert.Equal(0, await Call(context, "asset_refresh"));
        Assert.Contains("\"succeeded\":true", output.ToString());
        Assert.Single(server.Requests, request => request.Path == "/tools/asset_refresh");
    }

    [Fact]
    public async Task ARefreshWhoseScriptsDoNotCompileFailsWithTheErrors()
    {
        using var server = new FakeUnityServer()
            .Enqueue(200, CompiledAt("before"))
            .Enqueue(200, """{"status":"success","result":{"refreshed":true,"compiling":true}}""")
            .Enqueue(200, """{"status":"success","result":{"isCompiling":false,"isUpdating":false,"completedAt":"t","succeeded":false,"errorCount":1,"messages":[{"message":"CS1002"}]}}""");
        var (context, output, error) = Context(server);

        Assert.Equal(1, await Call(context, "asset_refresh"));
        Assert.Contains("CS1002", output.ToString());
        Assert.Contains("compile_failed", error.ToString());
    }

    /// <summary>A long import becomes a job, and the reload after it takes the job away.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARefreshWhoseJobIsLostToTheReloadIsNotRepeated(bool serverIsBack)
    {
        using var server = new FakeUnityServer()
            .Enqueue(200, CompiledAt("before"))
            .Enqueue(200, """{"status":"success","result":{"state":"running","jobId":"j1"}}""");
        Lose(server, serverIsBack).Enqueue(200, CompiledAt("after"));
        var (context, output, _) = Context(server);

        Assert.Equal(0, await Call(context, "asset_refresh"));
        Assert.Contains("\"succeeded\":true", output.ToString());
        Assert.Single(server.Requests, request => request.Path == "/tools/asset_refresh");
    }

    /// <summary>The status still describes the compile before the refresh, which says nothing about this one.</summary>
    [Theory]
    [InlineData("before", "before", false)]
    [InlineData("before", "before", true)]
    [InlineData(null, null, false)]
    public async Task ALostRefreshDoesNotReportTheCompileBeforeIt(string? was, string? now, bool serverIsBack)
    {
        using var server = new FakeUnityServer()
            .Enqueue(200, CompiledAt(was))
            .Enqueue(200, """{"status":"success","result":{"state":"running","jobId":"j1"}}""");
        Lose(server, serverIsBack).Enqueue(200, CompiledAt(now));
        var (context, output, error) = Context(server);

        Assert.Equal(1, await Call(context, "asset_refresh"));
        Assert.DoesNotContain("succeeded", output.ToString());
        Assert.Contains("job_interrupted", error.ToString());
        Assert.Single(server.Requests, request => request.Path == "/tools/asset_refresh");
    }

    /// <summary>A poll meets the reload as a dropped connection, or comes after it to a server without the job.</summary>
    private static FakeUnityServer Lose(FakeUnityServer server, bool serverIsBack) => serverIsBack
        ? server.Enqueue(404, """{"status":"error","error":{"code":"job_not_found","message":"No such job."}}""")
        : server.EnqueueDrop();

    /// <summary>A call the reloading server failed before running is sent again.</summary>
    /// <remarks>A compile or play mode change a moment earlier sets off that reload, so the next call in a chain met it.</remarks>
    [Fact]
    public async Task ACallTheServerDroppedBeforeRunningIsSentAgain()
    {
        using var server = new FakeUnityServer()
            .Enqueue(409, """{"status":"error","error":{"code":"server_stopped","message":"Unity MCP server stopped before this work started."}}""")
            .Enqueue(200, """{"status":"success","result":{"written":true}}""");
        var (context, output, _) = Context(server);

        Assert.Equal(0, await Call(context, "inspect_write", "--object_path", "/A", "--property_path", "m_Name", "--value", "B"));
        Assert.Contains("\"written\":true", output.ToString());
        Assert.Equal(2, server.Requests.Count);
    }

    [Theory]
    [InlineData("Domain reload.")]
    [InlineData("Unity MCP server stopped.")]
    public async Task AnInterruptedAsyncSnippetIsNeverSentAgainDuringTheSyncWait(string reason)
    {
        using var server = new FakeUnityServer();
        var effects = 0;
        server.Route("/tools/execute_code", () =>
        {
            effects++;
            return new ScriptedResponse(409,
                new System.Text.Json.Nodes.JsonObject
                {
                    ["status"] = "error",
                    ["error"] = new System.Text.Json.Nodes.JsonObject { ["code"] = "execution_interrupted", ["message"] = reason },
                }.ToJsonString());
        });
        var (context, _, _) = Context(server);
        var error = await Assert.ThrowsAsync<UnityError>(() => Call(context, "execute_code", "--code", "await McpSnippet.NextFrame();"));
        Assert.Equal("execution_interrupted", error.Code);
        Assert.Equal(1, effects);
        Assert.Single(server.Requests);
    }

    [Theory]
    [InlineData("Domain reload.")]
    [InlineData("Unity MCP server stopped.")]
    public async Task AnInterruptedJobFailsWithoutRepeatingTheOriginalSnippet(string reason)
    {
        using var server = new FakeUnityServer();
        var effects = 0;
        server.Route("/tools/execute_code", () =>
        {
            effects++;
            return new ScriptedResponse(202, """{"status":"success","result":{"state":"running","jobId":"j1"}}""");
        });
        server.Route("/jobs/j1", () => new ScriptedResponse(200,
            new System.Text.Json.Nodes.JsonObject
            {
                ["status"] = "success",
                ["result"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["id"] = "j1",
                    ["status"] = "failed",
                    ["errorCode"] = "execution_interrupted",
                    ["error"] = reason,
                },
            }.ToJsonString()));
        var (context, _, error) = Context(server);
        Assert.Equal(1, await Call(context, "execute_code", "--code", "await McpSnippet.NextFrame();"));
        Assert.Contains("execution_interrupted", error.ToString());
        Assert.Equal(1, effects);
        Assert.Single(server.Requests, request => request.Path == "/tools/execute_code");
    }

    [Fact]
    public async Task AJobWhoseListenerClosesStopsWaitingWithoutReplayingTheSnippet()
    {
        using var server = new FakeUnityServer()
            .Enqueue(202, """{"status":"success","result":{"state":"running","jobId":"j1"}}""")
            .EnqueueDrop();
        var (context, _, _) = Context(server);
        var error = await Assert.ThrowsAsync<UnityError>(() => Call(context, "execute_code", "--code", "await McpSnippet.NextFrame();"));
        Assert.Equal("job_interrupted", error.Code);
        Assert.Equal(2, server.Requests.Count);
        Assert.Equal("/jobs/j1", server.Requests[1].Path);
    }

    [Fact]
    public async Task AClosedListenerDuringTheSyncWaitDoesNotReplayTheSnippet()
    {
        using var server = new FakeUnityServer().EnqueueDrop();
        var (context, _, _) = Context(server);
        await Assert.ThrowsAsync<UnityError>(() => Call(context, "execute_code", "--code", "await McpSnippet.NextFrame();"));
        Assert.Single(server.Requests);
    }

    [Fact]
    public async Task NoWaitPrintsTheFirstAnswer()
    {
        using var server = new FakeUnityServer()
            .Enqueue(200, """{"status":"success","result":{"deferred":true,"action":"play"}}""");
        var (context, output, _) = Context(server);

        Assert.Equal(0, await Call(context, "play_mode_play", "--no-wait"));
        Assert.Contains("deferred", output.ToString());
        Assert.Single(server.Requests);
    }

    [Fact]
    public async Task WordsLeftAfterTheToolNameAreRefusedBeforeAnythingIsSent()
    {
        var context = new CommandContext
        {
            Out = new StringWriter(),
            Err = new StringWriter(),
            ReadDescriptors = () => throw new InvalidOperationException("must not resolve"),
        };

        Assert.Equal(2, await Program.Run(["call", "gameobject_create", "--name", "Spawner", "Child"], context));
    }
}
