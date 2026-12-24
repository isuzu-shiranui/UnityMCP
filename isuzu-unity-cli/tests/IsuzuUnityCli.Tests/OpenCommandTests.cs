using IsuzuUnityCli.Cli;
using IsuzuUnityCli.Commands;
using IsuzuUnityCli.Discovery;
using IsuzuUnityCli.Http;
using IsuzuUnityCli.Tests.Fakes;
using Xunit;

namespace IsuzuUnityCli.Tests;

[Collection("environment")]
public sealed class OpenCommandTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("isuzu-open-").FullName;
    private readonly List<InstanceDescriptor> _running = new();
    private readonly List<string> _started = new();
    private readonly StringWriter _error = new();
    private string? _directory;
    private bool _alive = true;
    private bool _held;
    private Action _onStart = () => { };

    public OpenCommandTests()
    {
        Write("Assets/a.txt", "");
        Write("ProjectSettings/ProjectVersion.txt", "m_EditorVersion: 6000.0.35f1\nm_EditorVersionWithRevision: 6000.0.35f1 (x)\n");
        Write("Packages/manifest.json", "{\"dependencies\":{\"jp.shiranui-isuzu.unity-mcp\":\"4.5.0\"}}");
    }

    public void Dispose() => Directory.Delete(_root, true);

    private void Write(string path, string text)
    {
        var full = Path.Combine(_root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
    }

    private Task<int> Open(string installed = "6000.0.35f1", params string[] argv)
    {
        var context = new CommandContext
        {
            Out = new StringWriter(),
            Err = _error,
            ReadDescriptors = () => _running.ToList(),
            WorkingDirectory = _directory ?? Path.Combine(_root, "Assets"),
            Client = new UnityHttpClient(new RetryOptions
            {
                InitialBackoffMs = 5,
                MaxBackoffMs = 20,
                BudgetMs = 200,
                PerAttemptTimeoutMs = 2000,
            }),
        };
        var host = new OpenCommand.Host(
            () => new Dictionary<string, string> { [installed] = "unity-" + installed },
            _ => _held,
            (executable, _) =>
            {
                _started.Add(executable);
                _onStart();
                return 42;
            },
            _ => _alive);

        return OpenCommand.Run(ArgParser.Parse(["open", .. argv]), context, host, pollIntervalMs: 5);
    }

    private InstanceDescriptor Published(FakeUnityServer server)
    {
        var fake = server.Descriptor();

        return new InstanceDescriptor
        {
            ProjectPath = Path.Combine(_root, "Assets"),
            ProjectName = "Game",
            Port = fake.Port,
            Token = fake.Token,
            Endpoint = fake.Endpoint,
        };
    }

    private static FakeUnityServer Editor() => new FakeUnityServer()
        .Route("/health", 200, EditorHoldTests.Health(null))
        .Route("/tools/compile_status", 200, """{"status":"success","result":{"isCompiling":false,"isUpdating":false}}""");

    [Fact]
    public async Task StartsTheVersionTheProjectNamesAndReturnsWhenItIsReady()
    {
        using var server = Editor();
        _onStart = () => _running.Add(Published(server));

        Assert.Equal(0, await Open());
        Assert.Equal("unity-6000.0.35f1", Assert.Single(_started));
    }

    [Fact]
    public async Task AnEditorThatHasTheProjectOpenIsNotStartedAgain()
    {
        using var server = Editor();
        _running.Add(Published(server));

        Assert.Equal(0, await Open("6000.0.35f1", _root));
        Assert.Empty(_started);
    }

    [Fact]
    public async Task TheFolderIsTakenFromTheArgumentOrTheOption()
    {
        using var server = Editor();
        _running.Add(Published(server));
        _directory = Path.GetTempPath();

        Assert.Equal(0, await Open("6000.0.35f1", _root));
        Assert.Equal(0, await Open("6000.0.35f1", "--project", _root));
        Assert.Equal(2, (await Assert.ThrowsAsync<CliException>(() => Open())).ExitCode);
        Assert.Equal(2, (await Assert.ThrowsAsync<CliException>(() => Open("6000.0.35f1", _root, "more"))).ExitCode);
    }

    [Fact]
    public async Task AnotherVersionIsNeverUsedInstead()
    {
        var error = await Assert.ThrowsAsync<CliException>(() => Open("6000.3.1f1"));

        Assert.Equal(3, error.ExitCode);
        Assert.Contains("needs Unity 6000.0.35f1", error.Message);
        Assert.Contains("Installed: 6000.3.1f1", error.Message);
        Assert.Empty(_started);
    }

    [Fact]
    public async Task AProjectThatWouldNeverAnswerIsNotStarted()
    {
        _held = true;
        Assert.Contains("already open", (await Assert.ThrowsAsync<CliException>(() => Open())).Message);

        _held = false;
        Write("Packages/manifest.json", "{\"dependencies\":{}}");
        Assert.Contains("does not have the package", (await Assert.ThrowsAsync<CliException>(() => Open())).Message);
        Assert.Empty(_started);
    }

    [Fact]
    public async Task UnityClosingBeforeItsServerStartsEndsTheWait()
    {
        _alive = false;

        Assert.Equal(1, await Open());
        Assert.Contains("closed before", _error.ToString());
    }

    [Fact]
    public void ALockFileLeftBehindDoesNotCountAsAnOpenEditor()
    {
        Assert.False(UnityEditors.HoldsOpen(_root));

        Write("Temp/UnityLockfile", "");
        Assert.False(UnityEditors.HoldsOpen(_root));

        using var held = new FileStream(
            Path.Combine(_root, "Temp", "UnityLockfile"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.True(UnityEditors.HoldsOpen(_root));
    }
}
