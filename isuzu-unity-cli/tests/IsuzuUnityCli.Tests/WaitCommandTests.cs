using System.Text.Json.Nodes;
using IsuzuUnityCli.Cli;
using IsuzuUnityCli.Commands;
using IsuzuUnityCli.Discovery;
using IsuzuUnityCli.Http;
using IsuzuUnityCli.Tests.Fakes;
using Xunit;

namespace IsuzuUnityCli.Tests;

[Collection("environment")]
public sealed class WaitCommandTests
{
    private const string Idle = """{"status":"success","result":{"isCompiling":false,"isUpdating":false}}""";
    private const string Compiling = """{"status":"success","result":{"isCompiling":true,"isUpdating":false}}""";
    private const string Importing = """{"status":"success","result":{"isCompiling":false,"isUpdating":true}}""";
    private const string Queued = """{"status":"success","result":{"state":"running","jobId":"compile_status-1"}}""";

    private static (CommandContext Context, StringWriter Out, StringWriter Err) Context(
        Func<IReadOnlyList<InstanceDescriptor>> descriptors)
    {
        var output = new StringWriter();
        var error = new StringWriter();

        var context = new CommandContext
        {
            Out = output,
            Err = error,
            ReadDescriptors = descriptors,
            WorkingDirectory = Path.GetTempPath(),
            Client = new UnityHttpClient(new RetryOptions
            {
                InitialBackoffMs = 5,
                MaxBackoffMs = 20,
                BudgetMs = 200,
                PerAttemptTimeoutMs = 2000,
            }),
        };

        return (context, output, error);
    }

    private static (CommandContext Context, StringWriter Out, StringWriter Err) Context(FakeUnityServer server) =>
        Context(() => new List<InstanceDescriptor> { server.Descriptor() });

    private static Task<int> Wait(CommandContext context, params string[] argv) =>
        WaitCommand.Run(ArgParser.Parse(["wait", .. argv]), context, pollIntervalMs: 5);

    [Fact]
    public async Task AnIdleEditorIsReadyAtOnce()
    {
        using var server = new FakeUnityServer()
            .Route("/health", 200, EditorHoldTests.Health(null))
            .Route("/tools/compile_status", 200, Idle);
        var (context, output, error) = Context(server);

        Assert.Equal(0, await Wait(context));

        var printed = JsonNode.Parse(output.ToString())!;
        Assert.True(printed["ready"]!.GetValue<bool>());
        Assert.Equal("Fake", printed["project"]!.GetValue<string>());
        Assert.Equal("6000.0.35f1", printed["unity"]!.GetValue<string>());
        Assert.Equal("", error.ToString());
    }

    [Fact]
    public async Task ACompileIsWaitedOut()
    {
        var asked = 0;
        using var server = new FakeUnityServer()
            .Route("/health", 200, EditorHoldTests.Health(null))
            .Route("/tools/compile_status", () => new ScriptedResponse(200, ++asked < 4 ? Compiling : Idle));
        var (context, _, _) = Context(server);

        Assert.Equal(0, await Wait(context));
        Assert.Equal(4, asked);
    }

    [Theory]
    [InlineData(Compiling, "compiling scripts")]
    [InlineData(Importing, "importing assets")]
    public async Task ACompileThatOutlastsTheWaitExitsSix(string status, string said)
    {
        using var server = new FakeUnityServer()
            .Route("/health", 200, EditorHoldTests.Health(null))
            .Route("/tools/compile_status", 200, status);
        var (context, output, error) = Context(server);

        // Long enough for the first /health and compile_status to answer: a deadline that passes
        // before either has nothing to report and exits 4.
        Assert.Equal(6, await Wait(context, "--timeout", "1"));
        Assert.Contains("error [editor_busy]", error.ToString());
        Assert.Contains(said, error.ToString());
        Assert.Equal("", output.ToString());
    }

    /// <summary>
    /// A dialog is said as soon as it is seen, while someone can still answer it, and the main
    /// thread is not sent a request it would only queue behind the dialog.
    /// </summary>
    [Fact]
    public async Task ADialogExitsFiveAndIsNamedOnce()
    {
        using var server = new FakeUnityServer()
            .Route("/health", 200, EditorHoldTests.Health("dialog", EditorHoldTests.SaveDialog));
        var (context, _, error) = Context(server);

        Assert.Equal(5, await Wait(context, "--timeout", "0.15"));

        var lines = error.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);
        Assert.Contains("Scene(s) Have Been Modified", lines[0]);
        Assert.Contains("error [awaiting_dialog]", lines[1]);
        Assert.DoesNotContain(server.Requests, r => r.Path.StartsWith("/tools/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ADialogThatIsAnsweredLetsTheWaitEnd()
    {
        var asked = 0;
        using var server = new FakeUnityServer()
            .Route("/health", () => new ScriptedResponse(
                200, ++asked < 3 ? EditorHoldTests.Health("dialog", EditorHoldTests.SaveDialog) : EditorHoldTests.Health(null)))
            .Route("/tools/compile_status", 200, Idle);
        var (context, _, error) = Context(server);

        Assert.Equal(0, await Wait(context));
        Assert.Single(error.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries));
    }

    [Fact]
    public async Task AMainThreadThatDoesNotGetToTheRequestIsNotReady()
    {
        using var server = new FakeUnityServer()
            .Route("/health", 200, EditorHoldTests.Health(null))
            .Route("/tools/compile_status", 200, Queued);
        var (context, _, error) = Context(server);

        Assert.Equal(4, await Wait(context, "--timeout", "0.1"));
        Assert.Contains("not ready after", error.ToString());
    }

    /// <summary>The step after starting Unity: nothing is published yet, and then it is.</summary>
    [Fact]
    public async Task AnEditorThatIsNotOpenYetIsWaitedFor()
    {
        using var server = new FakeUnityServer()
            .Route("/health", 200, EditorHoldTests.Health(null))
            .Route("/tools/compile_status", 200, Idle);
        var reads = 0;
        var (context, _, _) = Context(() => ++reads < 4
            ? new List<InstanceDescriptor>()
            : new List<InstanceDescriptor> { server.Descriptor() });

        Assert.Equal(0, await Wait(context));
    }

    [Fact]
    public async Task NoEditorAtAllExitsThree()
    {
        var (context, _, error) = Context(() => new List<InstanceDescriptor>());

        Assert.Equal(3, await Wait(context, "--timeout", "0.05"));
        Assert.Contains("No Editor to wait for appeared", error.ToString());
    }

    /// <summary>Several Editors and no way to choose is not something time resolves.</summary>
    [Fact]
    public async Task SeveralEditorsToChooseFromIsRefusedWithoutWaiting()
    {
        var (context, _, _) = Context(() => new List<InstanceDescriptor>
        {
            FakeUnityServer.DescriptorFor(1, "One"),
            FakeUnityServer.DescriptorFor(2, "Two"),
        });

        var refused = await Assert.ThrowsAsync<CliException>(() => Wait(context, "--timeout", "30"));

        Assert.Equal(3, refused.ExitCode);
        Assert.True(WaitCommand.IsAmbiguous(refused.Message));
    }

    [Fact]
    public async Task AListenerThatIsDownIsWaitedOutAsAReload()
    {
        var port = FakeUnityServer.FreePort();
        var (context, _, error) = Context(() => new List<InstanceDescriptor> { FakeUnityServer.DescriptorFor(port) });

        Assert.Equal(4, await Wait(context, "--timeout", "0.3"));
        Assert.Contains("not ready after", error.ToString());
    }

    [Fact]
    public async Task ATimeoutThatIsNotANumberIsRefused()
    {
        var (context, _, _) = Context(() => new List<InstanceDescriptor>());

        Assert.Equal(2, (await Assert.ThrowsAsync<CliException>(() => Wait(context, "--timeout", "soon"))).ExitCode);
    }
}
