using IsuzuUnityCli.Cli;
using IsuzuUnityCli.Commands;
using IsuzuUnityCli.Discovery;
using IsuzuUnityCli.Http;
using IsuzuUnityCli.Tests.Fakes;
using Xunit;

namespace IsuzuUnityCli.Tests;

[Collection("environment")]
public sealed class CloseCommandTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("isuzu-close-").FullName;
    private readonly FakeUnityServer _server = new();
    private readonly StringWriter _out = new();
    private readonly StringWriter _error = new();
    private readonly InstanceDescriptor _editor;
    private string _directory;
    private int _polls;
    private int _pollsUntilGone = 3;

    public CloseCommandTests()
    {
        _directory = _root;
        Directory.CreateDirectory(Path.Combine(_root, "Assets"));
        Directory.CreateDirectory(Path.Combine(_root, "ProjectSettings"));
        File.WriteAllText(Path.Combine(_root, "ProjectSettings", "ProjectVersion.txt"), "m_EditorVersion: 6000.0.35f1");
        _server.Route("/health", 200, EditorHoldTests.Health(null));
        _server.Route("/tools/editor_quit", 200, """{"status":"success","result":{"closing":true}}""");
        var fake = _server.Descriptor();
        _editor = new InstanceDescriptor
        {
            ProjectPath = Path.Combine(_root, "Assets"),
            ProjectName = "Game",
            Port = fake.Port,
            Token = fake.Token,
            Endpoint = fake.Endpoint,
            Pid = 42,
        };
    }

    public void Dispose()
    {
        _server.Dispose();
        Directory.Delete(_root, true);
    }

    private Task<int> Close(params string[] argv)
    {
        var context = new CommandContext
        {
            Out = _out,
            Err = _error,
            ReadDescriptors = () => [_editor],
            WorkingDirectory = _directory,
            Client = new UnityHttpClient(new RetryOptions
            {
                InitialBackoffMs = 5,
                MaxBackoffMs = 20,
                BudgetMs = 200,
                PerAttemptTimeoutMs = 2000,
            }),
        };

        return CloseCommand.Run(ArgParser.Parse(["close", .. argv]), context, _ => ++_polls < _pollsUntilGone, pollIntervalMs: 5);
    }

    private IEnumerable<RecordedRequest> Quits() => _server.Requests.Where(r => r.Path == "/tools/editor_quit");

    [Fact]
    public async Task ReturnsOnceUnityHasGone()
    {
        Assert.Equal(0, await Close());
        Assert.Equal(3, _polls);
        Assert.Contains("\"closed\":true", _out.ToString());
        Assert.Contains("\"discard\":false", Assert.Single(Quits()).Body);
    }

    [Fact]
    public async Task DiscardIsPassedOnAndDoesNotTakeTheFolderAsItsValue()
    {
        _directory = Path.GetTempPath();

        Assert.Equal(0, await Close("--discard", _root));
        Assert.Contains("\"discard\":true", Assert.Single(Quits()).Body);
    }

    [Fact]
    public async Task ARefusalLeavesUnityOpenAndSaysWhy()
    {
        _server.Route("/tools/editor_quit", 409,
            """{"status":"error","error":{"code":"conflict","message":"unsaved changes in scene 'Untitled'"}}""");

        var refusal = await Assert.ThrowsAsync<UnityError>(() => Close());
        Assert.Contains("Untitled", refusal.Message);
        Assert.Equal(0, _polls);
    }

    [Fact]
    public async Task TheOnlyEditorRunningIsNotClosedUnlessItsProjectIsMeant()
    {
        _directory = Path.GetTempPath();

        Assert.Equal(2, (await Assert.ThrowsAsync<CliException>(() => Close())).ExitCode);
        Assert.Equal(3, (await Assert.ThrowsAsync<CliException>(() => Close("--project", "Gam"))).ExitCode);
        Assert.Empty(Quits());

        Assert.Equal(0, await Close("--project", "Game"));
    }

    [Fact]
    public async Task NothingIsQueuedBehindADialog()
    {
        _server.Route("/health", 200, EditorHoldTests.Health("dialog"));

        Assert.Equal(EditorHold.AwaitingDialog, await Close());
        Assert.Empty(Quits());
    }

    [Fact]
    public async Task UnityThatDoesNotCloseInTimeIsReportedAndLeftAlone()
    {
        _pollsUntilGone = int.MaxValue;

        Assert.Equal(EditorHold.TimedOut, await Close("--timeout", "0.05"));
        Assert.Contains("pid 42", _error.ToString());
    }
}
