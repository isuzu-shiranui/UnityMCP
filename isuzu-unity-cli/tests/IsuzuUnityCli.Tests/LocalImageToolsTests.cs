using System.Text.Json.Nodes;
using IsuzuUnityCli.Cli;
using IsuzuUnityCli.Commands;
using IsuzuUnityCli.Discovery;
using IsuzuUnityCli.Imaging;
using IsuzuUnityCli.Tests.Fakes;
using Xunit;

namespace IsuzuUnityCli.Tests;

/// <summary>
/// The image tools without the Editor. The files under Fixtures/images are what Unity 6000.0 answered to the
/// same calls, so the two implementations cannot drift apart unnoticed.
/// </summary>
[Collection("environment")]
public sealed class LocalImageToolsTests : IDisposable
{
    private static readonly string Images = Path.Combine(AppContext.BaseDirectory, "Fixtures", "images");
    private readonly string _folder = Directory.CreateTempSubdirectory("isuzu-images-").FullName;
    private readonly StringWriter _out = new();
    private readonly StringWriter _error = new();
    private IReadOnlyList<InstanceDescriptor> _editors = [];

    public void Dispose() => Directory.Delete(_folder, true);

    private Task<int> Call(params string[] argv)
    {
        var context = new CommandContext
        {
            Out = _out,
            Err = _error,
            ReadDescriptors = () => _editors,
            WorkingDirectory = _folder,
        };
        return CallCommand.Run(ArgParser.Parse(["call", .. argv]), context, pollIntervalMs: 5);
    }

    private static string Fixture(string name) => Path.Combine(Images, name);

    [Theory]
    [InlineData("noise")]
    [InlineData("smooth")]
    public async Task ACompareAnswersWhatUnityAnswers(string name)
    {
        Assert.Equal(0, await Call(
            "render_compare", "--before", Fixture(name + "-a.png"), "--after", Fixture(name + "-b.png"), "--grid", "5"));

        var expected = JsonNode.Parse(File.ReadAllText(Fixture(name + "-compare.json")));
        Assert.True(JsonNode.DeepEquals(expected, JsonNode.Parse(_out.ToString())), _out.ToString());
    }

    /// <summary>Rows of random bytes under each of the five filters, against Unity's reading of them.</summary>
    [Theory]
    [InlineData("filters-rgb")]
    [InlineData("filters-rgba")]
    public void EveryRowFilterIsRead(string name) =>
        AssertSamePixels(Fixture(name + "-unity.png"), Fixture(name + ".png"));

    [Fact]
    public async Task ASheetHasThePixelsUnityGivesIt()
    {
        var target = Path.Combine(_folder, "new", "sheet.png");

        Assert.Equal(0, await Call(
            "render_sheet", "--paths", Fixture("noise-a.png"), "--paths", Fixture("smooth-a.png"), "--paths", Fixture("smooth-b.png"),
            "--columns", "2", "--cell_width", "37", "--crop.x", "0.2", "--crop.height", "0.6", "--save_path", target));

        AssertSamePixels(Fixture("sheet-unity.png"), target);
        Assert.Contains("\"columns\":2", _out.ToString());
    }

    [Fact]
    public async Task ARelativePathIsUnderTheProject()
    {
        Directory.CreateDirectory(Path.Combine(_folder, "Game", "Logs"));
        File.Copy(Fixture("noise-a.png"), Path.Combine(_folder, "Game", "Logs", "a.png"));
        _editors = [new InstanceDescriptor { ProjectPath = Path.Combine(_folder, "Game", "Assets"), ProjectName = "Game" }];

        Assert.Equal(0, await Call("render_compare", "--before", "Logs/a.png", "--after", Fixture("noise-a.png")));
        Assert.Contains("\"identical\":true", _out.ToString());
    }

    [Fact]
    public async Task ARefusalNeedsNoEditor()
    {
        Assert.Equal(1, await Call("render_compare", "--before", Path.Combine(_folder, "no.png"), "--after", Fixture("noise-a.png")));
        Assert.Contains("not_found", _error.ToString());

        Assert.Equal(1, await Call("render_compare", "--before", Fixture("filters-rgb.png"), "--after", Fixture("noise-a.png")));
        Assert.Contains("different sizes", _error.ToString());

        Assert.Equal(1, await Call(
            "render_sheet", "--paths", Fixture("noise-a.png"), "--cell_width", "5000", "--save_path", Path.Combine(_folder, "s.png")));
        Assert.Contains("4096", _error.ToString());
    }

    /// <summary>What this side cannot answer exactly as Unity does goes to the Editor as before.</summary>
    [Theory]
    [InlineData("damaged")]
    [InlineData("other format")]
    [InlineData("unknown argument")]
    [InlineData("wrong type")]
    [InlineData("raw")]
    [InlineData("inline sheet")]
    public async Task TheRestIsLeftToTheEditor(string reason)
    {
        using var server = new FakeUnityServer().Default(200, """{"status":"success","result":{"from":"unity"}}""");
        _editors = [server.Descriptor()];
        var file = Path.Combine(_folder, "x.png");
        var bytes = File.ReadAllBytes(Fixture("noise-a.png"));

        if (reason == "damaged")
        {
            bytes[^30] ^= 0x55;
        }
        else if (reason == "other format")
        {
            bytes[0] = 0xFF;
        }

        File.WriteAllBytes(file, bytes);
        string[] compare = ["render_compare", "--before", file, "--after", file];

        Assert.Equal(0, await Call(reason switch
        {
            "unknown argument" => [.. compare, "--treshold", "3"],
            "wrong type" => [.. compare, "--threshold", "many"],
            "raw" => [.. compare, "--raw"],
            "inline sheet" => ["render_sheet", "--paths", file],
            _ => compare,
        }));
        Assert.Contains("unity", _out.ToString());
    }

    private static void AssertSamePixels(string expectedPath, string actualPath)
    {
        var expected = Png.Open(File.ReadAllBytes(expectedPath));
        var actual = Png.Open(File.ReadAllBytes(actualPath));

        Assert.NotNull(expected);
        Assert.NotNull(actual);
        Assert.Equal((expected.Width, expected.Height), (actual.Width, actual.Height));
        Assert.Equal(0, PictureDifference.Between(expected, actual, 0, 1)?.Changed);
    }
}
