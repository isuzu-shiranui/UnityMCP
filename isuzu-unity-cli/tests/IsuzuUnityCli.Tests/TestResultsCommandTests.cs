using System.Text.Json.Nodes;
using IsuzuUnityCli.Cli;
using IsuzuUnityCli.Commands;
using Xunit;

namespace IsuzuUnityCli.Tests;

public sealed class TestResultsCommandTests : IDisposable
{
    private const string Passed = """<test-case name="Ok" fullname="Game.Tests.Ok" result="Passed" duration="0.25" />""";

    private const string Skipped = """
        <test-case name="Later" fullname="Game.Tests.Later" result="Skipped"><reason><message><![CDATA[Needs a window.]]></message></reason></test-case>
        """;

    private readonly string _folder = Directory.CreateTempSubdirectory("isuzu-results-").FullName;
    private readonly StringWriter _out = new();
    private readonly StringWriter _err = new();

    public void Dispose() => Directory.Delete(_folder, true);

    private static string Failed(string name, string message = "Expected: 1") => $"""
        <test-case name="{name}" fullname="Game.Tests.{name}" result="Failed" duration="1.5" site="Test">
          <failure><message><![CDATA[  {message}
          But was: 2]]></message><stack-trace><![CDATA[at Game.Tests.{name} () in Tests.cs:12]]></stack-trace></failure>
          <output><![CDATA[seed 7]]></output>
        </test-case>
        """;

    private void Save(string file, params string[] cases) => File.WriteAllText(Path.Combine(_folder, file), $"""
        <?xml version="1.0" encoding="utf-8"?>
        <test-run id="2" result="Failed(Child)"><test-suite name="Game" fullname="Game" result="Failed" site="Child">
        <failure><message><![CDATA[One or more child tests had errors]]></message></failure>{string.Concat(cases)}</test-suite></test-run>
        """);

    private int Run(params string[] argv) => TestResultsCommand.Run(
        ArgParser.Parse(["test-results", .. argv]),
        new CommandContext { Out = _out, Err = _err, WorkingDirectory = _folder });

    private string[] Lines => _out.ToString().ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');

    [Fact]
    public void AFailureIsShownWithItsReason()
    {
        Save("a.xml", Passed, Failed("Broken"), Skipped);

        Assert.Equal(1, Run("a.xml"));
        Assert.Equal(
            [
                "a.xml: 3 tests, 1 passed, 1 failed, 1 skipped",
                "failed: Game.Tests.Broken",
                "  Expected: 1",
                "            But was: 2",
                "  at Game.Tests.Broken () in Tests.cs:12",
                "  output: seed 7",
                "skipped: Game.Tests.Later | Needs a window.",
            ],
            Lines.Select(line => line.Contains("But was", StringComparison.Ordinal) ? "            But was: 2" : line));
    }

    [Fact]
    public void ALineLoggedOverAndOverIsShownOnce()
    {
        Save("a.xml", Failed("Broken").Replace("seed 7", "seed 7\nno camera\nno camera\nno camera\ndone", StringComparison.Ordinal));

        Assert.Equal(1, Run("a.xml"));
        Assert.Equal(["  output: seed 7", "  no camera (x3)", "  done"], Lines[^3..]);
    }

    [Theory]
    [InlineData("9.3", "60.01", " (9.3 s before, 60.0 s now)")]
    [InlineData("0.2", "0.9", "")]
    public void AFailureShowsHowLongItTookBeforeAndNow(string before, string now, string note)
    {
        Save("before.xml", Passed.Replace("0.25", before, StringComparison.Ordinal));
        Save("after.xml", Failed("Ok").Replace("1.5", now, StringComparison.Ordinal));

        Assert.Equal(1, Run("after.xml", "--baseline", "before.xml"));
        Assert.Contains("new, passed before: failed: Game.Tests.Ok" + note, Lines);
    }

    [Fact]
    public void AMissingFileIsNamed()
    {
        Assert.Equal("'none.xml' does not exist.", Assert.Throws<CliException>(() => Run("none.xml")).Message);
    }

    [Fact]
    public void PassingTestsEndWithZero()
    {
        Save("a.xml", Passed);

        Assert.Equal(0, Run("a.xml"));
        Assert.Equal(["a.xml: 1 tests, 1 passed, 0 failed, 0 skipped"], Lines);
    }

    [Fact]
    public void ManyFailuresTakeOneLineEach()
    {
        Save("a.xml", Enumerable.Range(0, 11).Select(i => Failed($"T{i}", new string('x', 500))).ToArray());

        Assert.Equal(1, Run("a.xml"));
        Assert.Equal(13, Lines.Length);
        Assert.All(Lines[1..12], line => Assert.EndsWith("xxx...", line));
    }

    [Fact]
    public void ALongMessageIsCutExceptInJson()
    {
        Save("a.xml", Failed("Broken", new string('x', 5000)));

        Run("a.xml");
        Assert.True(_out.ToString().Length < 1000);

        _out.GetStringBuilder().Clear();
        Assert.Equal(1, Run("a.xml", "--raw"));
        var root = JsonNode.Parse(_out.ToString())!;
        Assert.True(root["tests"]![0]!["message"]!.GetValue<string>().Length > 5000);
        Assert.Equal(1.5, root["tests"]![0]!["seconds"]!.GetValue<double>());
        Assert.Equal(1, root["files"]![0]!["failed"]!.GetValue<int>());
    }

    [Fact]
    public void TheFilterAlsoShowsWhatPassed()
    {
        Save("a.xml", Passed, Failed("Broken"));

        Assert.Equal(0, Run("a.xml", "--filter", "Ok$"));
        Assert.Equal(["a.xml: 1 tests, 1 passed, 0 failed, 0 skipped", "passed: Game.Tests.Ok"], Lines);
        Assert.Equal(1, Run("a.xml", "--filter", "Nothing"));
        Assert.Contains("matches the filter", _err.ToString());
    }

    [Fact]
    public void TheBaselineTellsNewFailuresFromOldOnes()
    {
        Save("before.xml", Failed("Known"), Failed("Ok"), Failed("Gone"));
        Save("after.xml", Passed, Failed("Known"), Failed("Broken"));

        Assert.Equal(1, Run("after.xml", "--baseline", "before.xml"));
        Assert.Contains("against the baseline: 1 new, 1 known", Lines);
        Assert.Contains("new, not in the baseline: failed: Game.Tests.Broken", Lines);
        Assert.Contains("failed before too: Game.Tests.Known (1.5 s before, 1.5 s now) | Expected: 1 But was: 2", Lines);
        Assert.Contains("fixed: Game.Tests.Ok", Lines);
        Assert.Contains("failed before and did NOT run now: Game.Tests.Gone", Lines);

        Save("passed.xml", Passed);
        Save("failed.xml", Failed("Ok"));
        Assert.Equal(1, Run("failed.xml", "--baseline", "passed.xml"));
        Assert.Contains(Lines, line => line.StartsWith("new, passed before: failed: Game.Tests.Ok (", StringComparison.Ordinal));

        Save("same.xml", Failed("Known"));
        Assert.Equal(0, Run("same.xml", "--baseline", "before.xml"));
    }

    [Fact]
    public void AnInconclusiveTestIsNamedAsOne()
    {
        Save("a.xml", Passed, """<test-case fullname="Game.Tests.Maybe" result="Inconclusive" />""");

        Assert.Equal(1, Run("a.xml"));
        Assert.Equal(["a.xml: 2 tests, 1 passed, 0 failed, 1 inconclusive, 0 skipped", "inconclusive: Game.Tests.Maybe"], Lines);
    }

    [Fact]
    public void CasesThatFailAlikeAreShownOnce()
    {
        static string Case(int argument, string message) => $"""
            <test-case fullname="Game.Tests.Size({argument})" classname="Game.Tests" methodname="Size" result="Failed"><failure><message>{message}</message></failure></test-case>
            """;

        Save("a.xml", Case(1, "Too large"), Case(2, "Too large"), Case(3, "Too small"));

        Assert.Equal(1, Run("a.xml"));
        Assert.Equal(
            ["failed: Game.Tests.Size(1) and 1 more with other arguments", "  Too large", "failed: Game.Tests.Size(3)", "  Too small"],
            Lines[1..]);
    }

    [Fact]
    public void SkippedTestsAreCountedByReason()
    {
        Save("a.xml", Passed, Skipped, Skipped.Replace("Later", "Other"), Skipped.Replace("Needs a window.", "Slow"));

        Assert.Equal(0, Run("a.xml"));
        Assert.Equal(["skipped: Game.Tests.Later and 1 more | Needs a window.", "skipped: Game.Tests.Later | Slow"], Lines[1..]);
    }

    [Fact]
    public void KnownFailuresDoNotCountAndAreMissedWhenTheyPass()
    {
        Save("a.xml", Passed, Failed("OldImage"));
        File.WriteAllLines(Path.Combine(_folder, "known.txt"), ["# images", "", @"\.OldImage$   # drawn by #1 of Unity", @"\.Ok$"]);

        Assert.Equal(0, Run("a.xml", "--known", "known.txt"));
        Assert.Equal(
            [@"known, 1 failed: \.OldImage$ | drawn by #1 of Unity", @"listed as known, but passed now: \.Ok$"],
            Lines[1..]);
    }

    [Fact]
    public void ATestThatWasExpectedHasToRun()
    {
        Save("a.xml", Passed, Skipped);

        Assert.Equal(0, Run("a.xml", "--expect", "Ok$"));
        Assert.Equal(1, Run("a.xml", "--expect", "Ok$", "--expect", "Later", "--expect", "Typo"));
        Assert.Equal(
            "expected, but did not run to a result: Later expected, but did not run to a result: Typo",
            _err.ToString().ReplaceLineEndings(" ").Trim());
    }

    [Fact]
    public void AStarNamesSeveralFiles()
    {
        Save("run_2.xml", Failed("Broken"));
        Save("run_1.xml", Passed);

        Assert.Equal(1, Run("run_*.xml"));
        Assert.StartsWith("run_1.xml: 1 tests, 1 passed", Lines[0]);
        Assert.StartsWith("run_2.xml: 1 tests, 0 passed, 1 failed", Lines[1]);
    }

    [Fact]
    public void AFailedTeardownIsAFailure()
    {
        Save("a.xml", $"""
            <test-suite name="Fixture" fullname="Game.Fixture" result="Failed" site="TearDown">
            <failure><message>TearDown : leaked</message></failure>{Passed}</test-suite>
            """);

        Assert.Equal(1, Run("a.xml"));
        Assert.Contains("failed: Game.Fixture (OneTimeTearDown)", Lines);
    }

    [Fact]
    public void ARunWithoutTestsIsNotASuccess()
    {
        Save("a.xml");

        Assert.Equal(1, Run("a.xml"));
        Assert.Contains("No tests ran in a.xml", _err.ToString());
    }

    [Theory]
    [InlineData("<test-run><test-suite>", "not complete XML")]
    [InlineData("<other />", "holds no test results")]
    public void AFileThatIsNoResultIsRefused(string text, string reason)
    {
        File.WriteAllText(Path.Combine(_folder, "a.xml"), text);

        var refused = Assert.Throws<CliException>(() => Run("a.xml"));
        Assert.Contains(reason, refused.Message);
        Assert.Equal(2, refused.ExitCode);
    }

    [Theory]
    [InlineData("missing.xml")]
    [InlineData("missing_*.xml")]
    [InlineData("a.xml", "--filter", "(")]
    [InlineData("a.xml", "--expect", "(")]
    [InlineData("a.xml", "--known", "missing.txt")]
    [InlineData]
    public void WrongArgumentsExitWithTwo(params string[] argv)
    {
        Save("a.xml", Passed);

        Assert.Equal(2, Assert.Throws<CliException>(() => Run(argv)).ExitCode);
    }
}
