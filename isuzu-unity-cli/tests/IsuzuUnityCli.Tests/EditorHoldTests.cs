using System.Text.Json.Nodes;
using IsuzuUnityCli.Commands;
using Xunit;

namespace IsuzuUnityCli.Tests;

public sealed class EditorHoldTests
{
    public const string SaveDialog =
        """{"handle":"1234","title":"Scene(s) Have Been Modified","message":"Do you want to save?","buttons":["Save","Don't Save","Cancel"]}""";

    private const string BusyWindow =
        """{"handle":"1","title":"Hold on (busy for 19:30)...","message":"Waiting for Unity's code to finish executing.","buttons":["Cancel","Skip Transcoding"]}""";

    private const string ProgressWindow =
        """{"handle":"1","title":"Running managed callbacks","message":"","buttons":["Cancel","Skip Transcoding"]}""";

    /// <summary>A /health envelope. <paramref name="blockedBy"/> null leaves the field out, as an older package does.</summary>
    public static string Health(string? blockedBy, string dialog = "null", long stalledMs = 0)
    {
        var field = blockedBy is null ? "" : $",\"blockedBy\":\"{blockedBy}\"";

        return "{\"status\":\"success\",\"result\":{\"unity\":\"6000.0.35f1\",\"queueDepth\":0,\"mainThread\":{"
            + $"\"stalledMs\":{stalledMs},\"dialog\":{dialog},\"dialogDetection\":\"windows\"{field}}}}}}}";
    }

    private static EditorHold.Finding? From(string envelope) =>
        EditorHold.From(JsonNode.Parse(envelope)!["result"]);

    [Fact]
    public void AnEditorThatKeepsUpHoldsNothing()
    {
        Assert.Null(From(Health(null)));
        Assert.Null(EditorHold.From(null));
        Assert.Null(EditorHold.From(JsonNode.Parse("""{"state":"running"}""")));
    }

    [Theory]
    [InlineData("dialog", 5, "awaiting_dialog")]
    [InlineData("call", 6, "editor_busy")]
    [InlineData("progress", 6, "editor_busy")]
    [InlineData("stalled", 6, "editor_busy")]
    public void TheEditorsOwnWordDecidesTheCode(string blockedBy, int exitCode, string code)
    {
        var finding = From(Health(blockedBy, SaveDialog, stalledMs: 9000));

        Assert.NotNull(finding);
        Assert.Equal(exitCode, finding.ExitCode);
        Assert.Equal(code, finding.Code);
        Assert.Equal(blockedBy, finding.Kind);
    }

    /// <summary>
    /// A package from before blockedBy still reports the dialog, and Unity's own busy and progress
    /// windows are dialogs by every test it applies: answering 5 for them would tell the caller
    /// to press a button that abandons the work.
    /// </summary>
    [Theory]
    [InlineData(SaveDialog, 0, "dialog")]
    [InlineData(BusyWindow, 0, "call")]
    [InlineData(ProgressWindow, 0, "progress")]
    [InlineData("null", 7400, "stalled")]
    public void AnOlderPackageIsReadFromTheDialogItself(string dialog, long stalledMs, string kind)
    {
        Assert.Equal(kind, From(Health(null, dialog, stalledMs))?.Kind);
    }

    [Fact]
    public void AShortStallIsNotAHold()
    {
        Assert.Null(From(Health(null, "null", stalledMs: 5000)));
    }

    [Fact]
    public void ADialogIsNamedWithItsButtons()
    {
        var message = From(Health("dialog", SaveDialog))!.Message;

        Assert.Contains("\"Scene(s) Have Been Modified\" with buttons Save / Don't Save / Cancel", message);
    }
}
