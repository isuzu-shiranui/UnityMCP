using System.Globalization;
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
    private bool _headless;
    private IReadOnlyList<string> _extra = [];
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
            (executable, _, headless, extra) =>
            {
                _extra = extra;
                _headless = headless;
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ScenesLeftByACrashAreKeptOutOfTheWay(bool earlierOnesAreThere)
    {
        using var server = Editor();
        Write("Temp/__Backupscenes/0.backup", "scene");
        var backups = Path.Combine(_root, "Temp", "__Backupscenes");
        var saved = Directory.GetLastWriteTime(backups).ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);

        if (earlierOnesAreThere)
        {
            Write($"Logs/SceneBackups/{saved}/0.backup", "earlier");
        }

        var leftAtStart = true;
        _onStart = () =>
        {
            leftAtStart = Directory.Exists(backups);
            _running.Add(Published(server));
        };

        Assert.Equal(0, await Open());
        Assert.False(leftAtStart);
        var kept = Path.Combine(_root, "Logs", "SceneBackups", earlierOnesAreThere ? saved + "-2" : saved);
        Assert.Equal("scene", File.ReadAllText(Path.Combine(kept, "0.backup")));
        Assert.Contains(kept, _error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ScenesOfARunningEditorAreLeftAlone()
    {
        Write("Temp/__Backupscenes/0.backup", "scene");
        _held = true;

        await Assert.ThrowsAsync<CliException>(() => Open());
        Assert.True(File.Exists(Path.Combine(_root, "Temp", "__Backupscenes", "0.backup")));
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

        // Still held: an Editor without the package never answers, so waiting for it is the wrong advice.
        Write("Packages/manifest.json", "{\"dependencies\":{}}");
        var refusal = (await Assert.ThrowsAsync<CliException>(() => Open())).Message;
        Assert.Contains("does not have the package", refusal);
        Assert.Contains("\"jp.shiranui-isuzu.unity-mcp\": \"https://github.com/", refusal);
        Assert.Empty(_started);
    }

    [Fact]
    public async Task WhatFollowsTheDashesGoesToUnity()
    {
        using var server = Editor();
        _onStart = () => _running.Add(Published(server));

        Assert.Equal(0, await Open("6000.0.35f1", _root, "--timeout", "30", "--", "-desiredWorkerCount", "2", "--raw"));
        Assert.Equal(["-desiredWorkerCount", "2", "--raw"], _extra);

        Assert.Equal(0, await Open("6000.0.35f1", _root, "--", "-desiredWorkerCount", "2"));
        Assert.Contains("have no effect", _error.ToString());
        Assert.Single(_started);
    }

    [Theory]
    [InlineData("-projectPath")]
    [InlineData("-BatchMode")]
    [InlineData("-quit")]
    public async Task UnityArgumentsThatWouldUndoTheCommandAreRefused(string argument)
    {
        var refusal = await Assert.ThrowsAsync<CliException>(() => Open("6000.0.35f1", "--", argument));
        Assert.Contains(argument, refusal.Message);
        Assert.Empty(_started);
    }

    [Fact]
    public async Task HeadlessIsPassedOnAndReported()
    {
        using var server = Editor();
        _onStart = () =>
        {
            var published = Published(server);
            published.Headless = true;
            _running.Add(published);
        };
        Write("Packages/manifest.json", "{\"dependencies\":{\"jp.shiranui-isuzu.unity-mcp\":\"4.6.0\"}}");

        Assert.Equal(0, await Open("6000.0.35f1", "--headless", _root));
        Assert.True(_headless);
        Assert.Contains("without a window", _error.ToString());

        Assert.Equal(0, await Open("6000.0.35f1", _root));
        Assert.Contains("already open headless", _error.ToString());
        Assert.Single(_started);
    }

    [Fact]
    public async Task APackageThatWouldNeverAnswerHeadlessIsNotStarted()
    {
        async Task<string> Refusal() =>
            (await Assert.ThrowsAsync<CliException>(() => Open("6000.0.35f1", "--headless"))).Message;

        Assert.Contains("older than --headless", await Refusal());

        Write("Packages/manifest.json", "{\"dependencies\":{\"jp.shiranui-isuzu.unity-mcp\":\"file:../Copy\"}}");
        Write("Copy/Editor/Core/McpEditorInitializer.cs", "class Old {}");
        Assert.Contains("older than --headless", await Refusal());
        Assert.Empty(_started);

        Write("Copy/Editor/Core/McpEditorInitializer.cs", "const string A = \"-unityMcpHeadless\";");
        Assert.True(UnityEditors.AnswersHeadless(_root, PackageInstall.Read(_root)));
    }

    [Fact]
    public async Task UnityClosingBeforeItsServerStartsEndsTheWait()
    {
        _alive = false;

        Assert.Equal(1, await Open());
        Assert.Contains("closed before", _error.ToString());
    }

    [Fact]
    public async Task UnityClosingAfterItWasSeenEndsTheWait()
    {
        using var server = Editor().Route("/health", () =>
        {
            _alive = false;
            return new ScriptedResponse(0, "") { Drop = true };
        });
        _onStart = () => _running.Add(Published(server));

        Assert.Equal(1, await Open("6000.0.35f1", "--timeout", "30"));
        Assert.Contains("closed before", _error.ToString());
    }

    [Fact]
    public async Task HeadlessThatDoesNotStartNamesTheCompileErrors()
    {
        _alive = false;
        Write("Packages/manifest.json", "{\"dependencies\":{\"jp.shiranui-isuzu.unity-mcp\":\"4.6.0\"}}");
        const string Line = "Assets\\A.cs(1,2): error CS0103: The name 'x' does not exist";
        _onStart = () => Write("Logs/isuzu-unity-cli-headless.log", $"start\n{Line}\n{Line}\nend");

        Assert.Equal(1, await Open("6000.0.35f1", "--headless"));
        Assert.Contains("(1 errors)", _error.ToString());
        Assert.Contains(Line, _error.ToString());
    }

    [Fact]
    public async Task HeadlessThatCannotResolveItsPackagesSaysWhich()
    {
        _alive = false;
        Write("Packages/manifest.json", "{\"dependencies\":{\"jp.shiranui-isuzu.unity-mcp\":\"4.6.0\"}}");
        _onStart = () => Write("Logs/isuzu-unity-cli-headless.log",
            "start\nAn error occurred while resolving packages:\n  Project has invalid dependencies:\n    a.b: not found\nunrelated");

        Assert.Equal(1, await Open("6000.0.35f1", "--headless"));
        Assert.Contains("    a.b: not found", _error.ToString());
        Assert.DoesNotContain("unrelated", _error.ToString());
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
