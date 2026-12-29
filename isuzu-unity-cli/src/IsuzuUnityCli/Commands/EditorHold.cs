using System.Text.Json.Nodes;
using IsuzuUnityCli.Discovery;
using IsuzuUnityCli.Http;

namespace IsuzuUnityCli.Commands;

/// <summary>
/// What keeps the Editor from answering when a wait runs out, as an exit code and an error code.
/// </summary>
/// <remarks>
/// A wait that ran out used to exit 4 whatever the reason, and the reason was a sentence on
/// stderr. A caller that branches on the exit code could not tell work that is merely slow from
/// an Editor that will not move until someone answers a dialog, and waiting again is right for
/// the first and never ends for the second.
/// </remarks>
public static class EditorHold
{
    /// <summary>The wait ran out with nothing visibly wrong; the work goes on.</summary>
    public const int TimedOut = 4;

    /// <summary>A dialog is waiting for an answer. Waiting longer does not help.</summary>
    public const int AwaitingDialog = 5;

    /// <summary>The Editor is compiling, importing, or inside a call that has not returned.</summary>
    public const int Busy = 6;

    /// <param name="Kind">dialog, call, progress, stalled or compiling.</param>
    public sealed record Finding(int ExitCode, string Code, string Kind, string Message);

    /// <summary>Above this the Editor says its main thread has not run, in packages older than <c>blockedBy</c>.</summary>
    private const long ReportThresholdMs = 5000;

    /// <summary>Asks /health, which answers off the main thread, what holds the Editor.</summary>
    /// <returns>Null when nothing does, or when the Editor could not be asked in time.</returns>
    public static async Task<Finding?> Read(CommandContext context, InstanceDescriptor instance, int timeoutMs = 2000)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(context.Cancellation);
        limit.CancelAfter(timeoutMs);

        try
        {
            var health = await context.Client.GetAsync(instance, "/health", limit.Token);
            return health.IsError ? null : From(health.Result);
        }
        catch (UnityError)
        {
            return null;
        }
        catch (OperationCanceledException) when (!context.Cancellation.IsCancellationRequested)
        {
            return null;
        }
    }

    /// <summary>Reads a /health result.</summary>
    public static Finding? From(JsonNode? health)
    {
        if ((health as JsonObject)?["mainThread"] is not JsonObject mainThread)
        {
            return null;
        }

        var dialog = mainThread["dialog"] as JsonObject;
        var stalledMs = mainThread["stalledMs"] is JsonValue s && s.TryGetValue<long>(out var ms) ? ms : 0;
        var kind = Text(mainThread["blockedBy"]) ?? Infer(dialog, stalledMs);

        switch (kind)
        {
            case "dialog":
                return new Finding(
                    AwaitingDialog,
                    "awaiting_dialog",
                    kind,
                    $"The Editor is showing a dialog{Describe(dialog)}, and nothing proceeds until it is answered. "
                    + "'isuzu-unity-cli call editor_dialog_list' reads it and editor_dialog_press answers it; "
                    + "waiting longer does not.");

            case "call":
                return new Finding(
                    Busy,
                    "editor_busy",
                    kind,
                    "The Editor's main thread is inside a call that has not returned. It clears when that call "
                    + "ends; the buttons on the busy window Unity may show do not end it.");

            case "progress":
                return new Finding(
                    Busy,
                    "editor_busy",
                    kind,
                    $"The Editor is showing a progress window{Describe(dialog)}. It clears on its own when the work behind it finishes.");

            case "stalled":
                return new Finding(
                    Busy,
                    "editor_busy",
                    kind,
                    $"The Editor's main thread has been busy for {stalledMs / 1000} s: it is running a script, "
                    + "importing, compiling scripts or shaders, or showing a dialog this tool cannot see.");

            default:
                return null;
        }
    }

    /// <summary>The Editor answers, and says it is compiling or importing.</summary>
    public static Finding Compiling(bool importing) => new(
        Busy,
        "editor_busy",
        "compiling",
        importing
            ? "The Editor is still importing assets."
            : "The Editor is still compiling scripts.");

    /// <summary>Prints the finding as an error line and returns its exit code, or 4 when there is none.</summary>
    public static int Report(CommandContext context, Finding? finding)
    {
        if (finding is null)
        {
            return TimedOut;
        }

        context.ReportError(finding.Code, finding.Message);
        return finding.ExitCode;
    }

    /// <summary>
    /// The judgement <c>blockedBy</c> carries, for a package that does not send it yet.
    /// </summary>
    private static string? Infer(JsonObject? dialog, long stalledMs)
    {
        if (dialog is not null)
        {
            if ((Text(dialog["message"]) ?? "").Contains("Waiting for Unity's code to finish executing", StringComparison.OrdinalIgnoreCase))
            {
                return "call";
            }

            var progress = (Text(dialog["title"]) ?? "").StartsWith("Hold on", StringComparison.OrdinalIgnoreCase)
                || (dialog["buttons"] as JsonArray ?? new JsonArray())
                    .Any(b => string.Equals(Text(b), "Skip Transcoding", StringComparison.OrdinalIgnoreCase));

            return progress ? "progress" : "dialog";
        }

        return stalledMs > ReportThresholdMs ? "stalled" : null;
    }

    private static string Describe(JsonObject? dialog)
    {
        if (dialog is null)
        {
            return "";
        }

        var text = Text(dialog["title"]) is { Length: > 0 } title ? $" \"{title}\"" : "";
        var buttons = (dialog["buttons"] as JsonArray ?? new JsonArray())
            .Select(Text)
            .Where(b => !string.IsNullOrEmpty(b))
            .ToList();

        return buttons.Count > 0 ? $"{text} with buttons {string.Join(" / ", buttons)}" : text;
    }

    private static string? Text(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
}
