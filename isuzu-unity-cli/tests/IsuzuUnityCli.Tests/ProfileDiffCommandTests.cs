using System.Text.Json.Nodes;
using IsuzuUnityCli.Cli;
using IsuzuUnityCli.Commands;
using Xunit;

namespace IsuzuUnityCli.Tests;

public sealed class ProfileDiffCommandTests : IDisposable
{
    private const string Before = """
        {"frames":120,"codeOptimization":"release","frameMs":{"median":[100,104,101],"p95":[150,160,155]},
         "markers":{
           "Main Thread/Draw":{"selfMs":[50,51,50],"totalMs":[60,61,60],"calls":[4140,4140,4140]},
           "Main Thread/Noisy":{"selfMs":[10,16,12],"totalMs":[10,16,12],"calls":[1,1,1]},
           "Main Thread/Removed":{"selfMs":[3,3,3],"totalMs":[3,3,3],"calls":[2,2,2]},
           "GPU/Opaque":{"selfMs":[7,7.2,7.1]}}}
        """;

    private const string After = """
        {"frames":120,"codeOptimization":"release","frameMs":{"median":[60,61,60],"p95":[151,158,153]},
         "markers":{
           "Main Thread/Draw":{"selfMs":[9,10,9],"totalMs":[58,59,58],"calls":[470,470,470]},
           "Main Thread/Noisy":{"selfMs":[15,16,14],"totalMs":[15,16,14],"calls":[1,1,1]},
           "GPU/Opaque":{"selfMs":[7,7.1,7.1]}}}
        """;

    private readonly string _folder = Directory.CreateTempSubdirectory("isuzu-diff-").FullName;
    private readonly StringWriter _out = new();

    public void Dispose() => Directory.Delete(_folder, true);

    private JsonNode Diff(string before, string after, params string[] options)
    {
        File.WriteAllText(Path.Combine(_folder, "before.json"), before);
        File.WriteAllText(Path.Combine(_folder, "after.json"), after);
        var context = new CommandContext { Out = _out, WorkingDirectory = _folder };

        Assert.Equal(0, ProfileDiffCommand.Run(
            ArgParser.Parse(["profile-diff", "before.json", "after.json", .. options]), context));
        return JsonNode.Parse(_out.ToString())!;
    }

    private static JsonNode Row(JsonNode diff, string marker) =>
        diff["markers"]!.AsArray().Single(row => row!["marker"]!.GetValue<string>() == marker)!;

    [Fact]
    public void TheLargestChangeComesFirstWithItsCalls()
    {
        var diff = Diff(Before, After);

        var first = diff["markers"]![0]!;
        Assert.Equal("Main Thread/Draw", first["marker"]!.GetValue<string>());
        Assert.Equal(-41, first["deltaMs"]!.GetValue<double>());
        Assert.False(first["withinNoise"]!.GetValue<bool>());
        Assert.Equal(-3670, first["calls"]!["delta"]!.GetValue<double>());
        Assert.Null(diff["notes"]);
    }

    [Fact]
    public void AChangeNoLargerThanTheLapsAreApartIsMarked()
    {
        var diff = Diff(Before, After);

        var noisy = Row(diff, "Main Thread/Noisy");
        Assert.Equal(3, noisy["deltaMs"]!.GetValue<double>());
        Assert.Equal(6, noisy["noiseMs"]!.GetValue<double>());
        Assert.True(noisy["withinNoise"]!.GetValue<bool>());

        Assert.False(diff["frameMs"]!["median"]!["withinNoise"]!.GetValue<bool>());
        Assert.True(diff["frameMs"]!["p95"]!["withinNoise"]!.GetValue<bool>());
    }

    [Fact]
    public void FramesWithoutFileClosingAreComparedWhenBothSidesHaveThem()
    {
        const string Without = "\"frameMsWithoutFileClosing\":{\"p95\":[50,51]},\"frameMs\"";

        var both = Diff(Before.Replace("\"frameMs\"", Without), After.Replace("\"frameMs\"", Without));
        Assert.Equal(1, both["frameMsWithoutFileClosing"]!["p95"]!["noiseMs"]!.GetValue<double>());

        _out.GetStringBuilder().Clear();
        Assert.Null(Diff(Before, After.Replace("\"frameMs\"", Without))["frameMsWithoutFileClosing"]);
    }

    [Fact]
    public void WhatTheMainThreadSpentTheFrameOnIsCompared()
    {
        static string With(string file, string parts) => file.Replace("\"frameMs\"", $"\"mainThread\":{{{parts}}},\"frameMs\"");

        var main = Diff(
            With(Before, "\"busyMs\":[20,21],\"waitGpuOrOsMs\":[5,5]"),
            With(After, "\"busyMs\":[20,20],\"waitGpuOrOsMs\":[0,0]"))["mainThread"]!;

        Assert.True(main["busyMs"]!["withinNoise"]!.GetValue<bool>());
        Assert.Equal(-5, main["waitGpuOrOsMs"]!["deltaMs"]!.GetValue<double>());
    }

    [Theory]
    [InlineData("[2.0,2.0]", "[0.4,0.6]", "[2.1,2.1]", "[1.0,1.2]", null)]
    [InlineData("[2.0,2.0]", "[0.4,0.6]", "[2.6,2.6]", "[0.4,0.6]", "The computer was 30")]
    [InlineData("[2.0,2.0]", "[0.4,0.6]", "[2.0,2.0]", "[3.4,3.6]", "Other programs used 0.5 cores before and 3.5 after")]
    public void ADifferentComputerIsNoted(string referenceBefore, string coresBefore, string referenceAfter, string coresAfter, string? note)
    {
        static string With(string file, string reference, string cores) =>
            file.Replace("\"frameMs\"", $"\"host\":{{\"referenceMs\":{reference},\"otherCores\":{cores}}},\"frameMs\"");

        var printed = Diff(With(Before, referenceBefore, coresBefore), With(After, referenceAfter, coresAfter));
        var notes = (printed["notes"] as JsonArray ?? []).Select(text => text!.GetValue<string>())
            .Where(text => text.StartsWith("The computer", StringComparison.Ordinal) || text.StartsWith("Other programs", StringComparison.Ordinal))
            .ToList();

        Assert.Equal(0.5, printed["host"]!["otherCores"]!["before"]!.GetValue<double>());

        if (note is null)
        {
            Assert.Empty(notes);
        }
        else
        {
            Assert.StartsWith(note, Assert.Single(notes));
        }
    }

    [Theory]
    [InlineData("C:/Game", "file:C:/render-old", null)]
    [InlineData("C:/Game", "file:C:/render-new", "Library/BurstCache")]
    [InlineData("C:/Other", "file:C:/render-new", "(file:C:/render-old before, file:C:/render-new after).")]
    public void ChangedPackagesAreNoted(string project, string version, string? note)
    {
        static string With(string file, string project, string version) => file.Replace("\"frameMs\"",
            $"\"project\":\"{project}\",\"packages\":{{\"com.a\":\"1.0.0\",\"com.render\":\"{version}\"}},\"frameMs\"");

        var notes = Diff(With(Before, "C:/Game", "file:C:/render-old"), With(After, project, version))["notes"] as JsonArray;

        if (note is null)
        {
            Assert.Null(notes);
            return;
        }

        var text = Assert.Single(notes!)!.GetValue<string>();
        Assert.StartsWith("Packages differ: com.render (", text);
        Assert.Contains(note, text);
        Assert.Equal(project == "C:/Game", text.Contains("BurstCache", StringComparison.Ordinal));
    }

    [Fact]
    public void ErrorsLoggedWhileMeasuringAreNoted()
    {
        const string Errors = """
            "loggedErrors":[0,4475,4706],"errorMessages":[{"message":"Index 12 is out of range","count":9000}],
            """;
        var broken = Before.Replace("\"frameMs\"", Errors + "\"frameMs\"");
        var clean = After.Replace("\"frameMs\"", "\"loggedErrors\":[0,0,0],\"frameMs\"");

        var note = Assert.Single(Diff(broken, clean)["notes"]!.AsArray())!.GetValue<string>();
        Assert.StartsWith("9181 errors were logged in 2 of 3 laps before, most often \"Index 12 is out of range\".", note);
    }

    [Theory]
    [InlineData("[9000,9000]", "[15000,15000]", "[15600,15600]", null)]
    [InlineData("[12000,12400]", "[15000,15000]", "[14000,16000]", "GPU memory was full in 1 of 2 laps after: Unity used 12400 MB and other programs 3600 MB of 16000 MB")]
    [InlineData("[5190,5190]", "[5200,5200]", "[9000,9000]", "GPU memory was full in 2 of 2 laps after")]
    public void FullGpuMemoryIsNoted(string used, string allowed, string all, string? note)
    {
        static string With(string file, string used, string allowed, string all) => file.Replace(
            "\"frameMs\"",
            $"\"host\":{{\"gpuMemoryMB\":{used},\"gpuMemoryBudgetMB\":{allowed},\"gpuMemoryAllMB\":{all},\"gpuMemorySizeMB\":[16000,16000]}},\"frameMs\"");

        var notes = (Diff(With(Before, "[9000,9000]", "[15000,15000]", "[13000,13000]"), With(After, used, allowed, all))["notes"] as JsonArray ?? [])
            .Select(text => text!.GetValue<string>())
            .Where(text => text.StartsWith("GPU memory", StringComparison.Ordinal))
            .ToList();

        if (note is null)
        {
            Assert.Empty(notes);
        }
        else
        {
            Assert.StartsWith(note, Assert.Single(notes));
        }
    }

    [Fact]
    public void AMarkerOnlyOneSideHasIsComparedWithNothing()
    {
        var removed = Row(Diff(Before, After), "Main Thread/Removed");

        Assert.Null(removed["after"]);
        Assert.Equal(-3, removed["deltaMs"]!.GetValue<double>());
        Assert.Equal(0, removed["calls"]!["after"]!.GetValue<double>());
    }

    [Fact]
    public void TotalTimeCanBeComparedAndTheGpuHasOnlyOneTime()
    {
        var diff = Diff(Before, After, "--by", "total", "--top", "4");

        Assert.Equal(-2, Row(diff, "Main Thread/Draw")["deltaMs"]!.GetValue<double>());
        Assert.Null(Row(diff, "GPU/Opaque")["calls"]);
        Assert.Equal(4, diff["compared"]!.GetValue<int>());
    }

    [Fact]
    public void TimesOfAnotherToolAreComparedByName()
    {
        var diff = Diff("""{"street":[155,157,154],"traffic":[251,250,252]}""", """{"street":[138,139,138],"traffic":[251,252,250]}""");

        Assert.Equal("street", diff["markers"]![0]!["marker"]!.GetValue<string>());
        Assert.Equal(-17, diff["markers"]![0]!["deltaMs"]!.GetValue<double>());
        Assert.Null(diff["markers"]![0]!["calls"]);
        Assert.True(Row(diff, "traffic")["withinNoise"]!.GetValue<bool>());
    }

    [Fact]
    public void FilesOfOneSideAreOneMeasurementWithAllTheirLaps()
    {
        File.WriteAllText(Path.Combine(_folder, "b2.json"), """{"frameMs":{"median":[120,121]},"markers":{"Draw":{"selfMs":[20,21],"calls":[4,4]},"Rare":{"selfMs":[8,8],"calls":[1,1]}}}""");
        File.WriteAllText(Path.Combine(_folder, "a2.json"), """{"frameMs":{"median":[101,102]},"markers":{"Draw":{"selfMs":[11,12],"calls":[2,2]}}}""");

        var diff = Diff(
            """{"frameMs":{"median":[100,101]},"markers":{"Draw":{"selfMs":[10,11],"calls":[4,4]}}}""",
            """{"frameMs":{"median":[90,91]},"markers":{"Draw":{"selfMs":[9,10],"calls":[2,2]}}}""",
            "--before", "b2.json", "--after", "a2.json");

        Assert.Equal(2, diff["files"]!["before"]!.GetValue<int>());
        var median = diff["frameMs"]!["median"]!;
        Assert.Equal(110.5, median["before"]!.GetValue<double>());
        Assert.Equal(21, median["noiseMs"]!.GetValue<double>());
        Assert.True(median["withinNoise"]!.GetValue<bool>());

        var draw = Row(diff, "Draw");
        Assert.Equal(-5, draw["deltaMs"]!.GetValue<double>());
        Assert.Equal(11, draw["noiseMs"]!.GetValue<double>());
        Assert.Equal(-2, draw["calls"]!["delta"]!.GetValue<double>());

        // Half of the laps before did not have it.
        Assert.Equal(4, Row(diff, "Rare")["before"]!.GetValue<double>());
        Assert.Equal(0.5, Row(diff, "Rare")["calls"]!["before"]!.GetValue<double>());
    }

    [Fact]
    public void ASideWithASingleStartOfUnityIsSaid()
    {
        static string Started(string at) => """{"editorStarted":"AT","markers":{"Draw":{"selfMs":[10,11]}}}""".Replace("AT", at);
        File.WriteAllText(Path.Combine(_folder, "b2.json"), Started("2"));
        File.WriteAllText(Path.Combine(_folder, "a2.json"), Started("4"));

        Assert.Null(Diff(Started("1"), Started("1"))["notes"]);
        _out.GetStringBuilder().Clear();
        Assert.Contains("single start", Assert.Single(Diff(Started("1"), Started("3"))["notes"]!.AsArray())!.GetValue<string>());
        _out.GetStringBuilder().Clear();
        Assert.Null(Diff(Started("1"), Started("3"), "--before", "b2.json", "--after", "a2.json")["notes"]);
    }

    [Fact]
    public void FilesOfOneSideThatDifferAreSaid()
    {
        File.WriteAllText(Path.Combine(_folder, "b2.json"), Before.Replace("release", "debug"));

        var note = Assert.Single(Diff(Before, After, "--before", "b2.json")["notes"]!.AsArray())!.GetValue<string>();

        Assert.Contains("codeOptimization", note);
    }

    [Fact]
    public void WhatElseDiffersIsSaid()
    {
        var notes = Diff(Before, After.Replace("release", "debug")).AsObject()["notes"]!.AsArray();

        Assert.Contains("codeOptimization", Assert.Single(notes)!.GetValue<string>());
    }

    [Fact]
    public void ARenderThreadInOnlyOneOfThemIsSaid()
    {
        var notes = Diff(
            Before.Replace("\"frames\"", "\"renderingThreading\":\"SingleThreaded\",\"frames\""),
            After.Replace("\"frames\"", "\"renderingThreading\":\"MultiThreaded\",\"frames\"")).AsObject()["notes"]!.AsArray();

        Assert.Contains("renderingThreading", Assert.Single(notes)!.GetValue<string>());
    }

    [Fact]
    public void OneLapCannotTellNoise()
    {
        var diff = Diff("""{"street":[155]}""", """{"street":[138]}""");

        Assert.Null(diff["markers"]![0]!["withinNoise"]);
        Assert.Contains("one lap", diff["notes"]![0]!.GetValue<string>());
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("[1,2]")]
    [InlineData("not json")]
    [InlineData("""{"street":"fast"}""")]
    public void AFileWithoutAMeasurementIsRefused(string content)
    {
        var refused = Assert.Throws<CliException>(() => Diff(content, After));
        Assert.Equal(2, refused.ExitCode);
        Assert.Contains("before.json", refused.Message);
    }

    [Theory]
    [InlineData("a.json")]
    [InlineData("a.json", "b.json", "c.json")]
    [InlineData("a.json", "b.json", "--by", "calls")]
    [InlineData("a.json", "b.json", "--top", "0")]
    [InlineData("a.json", "b.json", "--before")]
    public void ACommandLineItCannotFollowIsRefused(params string[] argv)
    {
        var context = new CommandContext { Out = _out, WorkingDirectory = _folder };
        var refused = Assert.Throws<CliException>(
            () => ProfileDiffCommand.Run(ArgParser.Parse(["profile-diff", .. argv]), context));
        Assert.Equal(2, refused.ExitCode);
    }
}
