using System.Text.Json.Nodes;
using IsuzuUnityCli.Cli;
using IsuzuUnityCli.Commands;
using IsuzuUnityCli.Http;
using IsuzuUnityCli.Tests.Fakes;
using Xunit;

namespace IsuzuUnityCli.Tests;

[Collection("environment")]
public sealed class VerifyBaselineTests : IDisposable
{
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"baseline-{Guid.NewGuid():N}.json");

    public void Dispose() => File.Delete(_file);

    [Fact]
    public async Task FailuresTheBaselineHasDoNotFailTheRun()
    {
        await Save("A.Old", "B.Old");

        var (exit, output) = await Run(["A.Old", "B.Old"], 2, "--baseline", _file);

        Assert.Equal(0, exit);
        Assert.Contains("0 new, 2 known", output);
        Assert.DoesNotContain("  Old: ", output);
    }

    [Fact]
    public async Task ANewFailureFailsTheRunAndIsTheOnlyOneCalledNew()
    {
        await Save("A.Old");

        // The same short name in another class is another test.
        var (exit, output) = await Run(["A.Old", "B.Old"], 2, "--baseline", _file, "--raw");
        var summary = JsonNode.Parse(output)!;

        Assert.Equal(1, exit);
        Assert.False(summary["ok"]!.GetValue<bool>());
        Assert.Equal("""["B.Old"]""", summary["tests"]!["baseline"]!["new"]!.ToJsonString());
        Assert.Equal(1, summary["tests"]!["baseline"]!["known"]!.GetValue<int>());
    }

    [Fact]
    public async Task ANameFailingMoreOftenThanBeforeIsNew()
    {
        await Save("A.Case");

        var (exit, output) = await Run(["A.Case", "A.Case"], 2, "--baseline", _file);

        Assert.Equal(1, exit);
        Assert.Contains("1 new, 1 known", output);
    }

    [Fact]
    public async Task AFailureThatIsGoneIsFixedOnlyWhenItPassed()
    {
        await Save("A.Old", "B.Fixed", "C.LeftOut", "D.Skipped");

        var (exit, output) = await Run(
            ["A.Old"], 1, [("B.Fixed", "passed"), ("D.Skipped", "skipped")], "--baseline", _file);

        Assert.Equal(0, exit);
        Assert.Contains("  fixed: B.Fixed\n", output);
        Assert.Contains("did NOT run now: C.LeftOut\n", output);
        Assert.Contains("did NOT run now: D.Skipped\n", output);
        Assert.DoesNotContain("fixed: D.Skipped", output);
    }

    [Fact]
    public async Task RawTellsTheFixedFromTheNotRun()
    {
        await Save("B.Fixed", "C.LeftOut");

        var (_, output) = await Run([], 0, [("B.Fixed", "passed")], "--baseline", _file, "--raw");
        var baseline = JsonNode.Parse(output)!["tests"]!["baseline"]!;

        Assert.Equal("[\"B.Fixed\"]", baseline["fixed"]!.ToJsonString());
        Assert.Equal("[\"C.LeftOut\"]", baseline["notRun"]!.ToJsonString());
    }

    [Fact]
    public async Task FailuresLeftUnnamedFailTheRun()
    {
        await Save("A.Old");

        var (exit, output) = await Run(["A.Old"], 3, "--baseline", _file);

        Assert.Equal(1, exit);
        Assert.Contains("2 more failed without being named", output);
    }

    [Theory]
    [InlineData("not json", "is not JSON")]
    [InlineData("""{"tests":null}""", "holds no test results")]
    [InlineData("""{"tests":{"status":"running","failures":[]}}""", "did not complete")]
    [InlineData("""{"tests":{"status":"completed","failed":2,"failures":[{"fullName":"A.Old"}]}}""", "names only some")]
    [InlineData("""{"tests":{"status":"completed","failed":1,"failures":[{"name":"Old"}]}}""", "without a fullName")]
    public async Task AFileThatCannotServeIsRefusedBeforeAnythingRuns(string content, string reason)
    {
        await File.WriteAllTextAsync(_file, content);
        using var server = new FakeUnityServer();

        var refused = await Assert.ThrowsAsync<CliException>(
            () => Verify(server, new StringWriter(), "--test", "--baseline", _file));

        Assert.Equal(2, refused.ExitCode);
        Assert.Contains(reason, refused.Message);
        Assert.Empty(server.Requests);
    }

    [Fact]
    public async Task ABaselineWithoutTestIsRefused()
    {
        using var server = new FakeUnityServer();

        var refused = await Assert.ThrowsAsync<CliException>(
            () => Verify(server, new StringWriter(), "--baseline", _file));

        Assert.Equal(2, refused.ExitCode);
        Assert.Contains("--test", refused.Message);
    }

    /// <summary>Writes the baseline the way a user does, from what --raw printed.</summary>
    private async Task Save(params string[] failures) =>
        await File.WriteAllTextAsync(_file, (await Run(failures, failures.Length, "--raw")).Output);

    private static Task<(int ExitCode, string Output)> Run(string[] failures, int failed, params string[] options) =>
        Run(failures, failed, null, options);

    /// <param name="others">What did not fail. Given only when a baseline failure is gone, which makes verify ask for these too.</param>
    private static async Task<(int ExitCode, string Output)> Run(
        string[] failures, int failed, (string Name, string Status)[]? others, params string[] options)
    {
        static JsonNode Result(string name, string status) => new JsonObject
        {
            ["name"] = name[(name.LastIndexOf('.') + 1)..],
            ["fullName"] = name,
            ["status"] = status,
            ["message"] = "boom",
        };

        JsonObject Response(IEnumerable<JsonNode> results) => new()
        {
            ["status"] = "success",
            ["result"] = new JsonObject
            {
                ["status"] = "completed",
                ["passed"] = 5,
                ["failed"] = failed,
                ["skipped"] = 0,
                ["results"] = new JsonArray(results.ToArray()),
            },
        };

        using var server = new FakeUnityServer()
            .Enqueue(200, """{"status":"success","result":{"started":true}}""")
            .Enqueue(200, Response(failures.Select(name => Result(name, "failed"))).ToJsonString());

        if (others is not null)
        {
            server.Enqueue(200, Response(failures.Select(name => Result(name, "failed"))
                .Concat(others.Select(other => Result(other.Name, other.Status)))).ToJsonString());
        }

        server.Enqueue(200, """{"status":"success","result":{"logs":[],"total":0}}""");
        var output = new StringWriter();

        return (await Verify(server, output, ["--no-compile", "--test", .. options]), output.ToString());
    }

    private static Task<int> Verify(FakeUnityServer server, StringWriter output, params string[] options)
    {
        var context = new CommandContext
        {
            Out = output,
            Err = new StringWriter(),
            ReadDescriptors = () => [server.Descriptor()],
            WorkingDirectory = Path.GetTempPath(),
            Client = new UnityHttpClient(new RetryOptions()),
        };

        return VerifyCommand.Run(ArgParser.Parse(["verify", .. options]), context, new VerifyPolling(TestIntervalMs: 5));
    }
}
