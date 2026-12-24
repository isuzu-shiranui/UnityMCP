using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using IsuzuUnityCli.Cli;
using IsuzuUnityCli.Discovery;
using IsuzuUnityCli.Http;

namespace IsuzuUnityCli.Commands;

/// <summary>Returns once the Editor would answer a call: open, not compiling, not importing, not held.</summary>
/// <remarks>
/// The step between "I started Unity" or "I changed a script" and the next call. Without it a
/// caller sleeps for a guessed time or loops over a call that fails until it does not, and a
/// hand-written loop has no way to notice a dialog, which never ends on its own.
/// </remarks>
public static class WaitCommand
{
    public static async Task<int> Run(
        ParsedArgs parsed,
        CommandContext context,
        int pollIntervalMs = 250,
        Func<string?>? gaveUp = null)
    {
        var timeout = Seconds(parsed.Option("timeout"), 300);
        var raw = parsed.HasFlag("raw");
        var waited = Stopwatch.StartNew();

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(context.Cancellation);
        deadline.CancelAfter(TimeSpan.FromSeconds(timeout));

        InstanceDescriptor? instance = null;
        EditorHold.Finding? hold = null;
        string? why = null;
        string? announced = null;

        try
        {
            while (true)
            {
                try
                {
                    instance = instance is null
                        ? context.ResolveInstance(parsed)
                        : context.RefreshInstance(instance, cancellation: deadline.Token);
                }
                catch (CliException e) when (e.ExitCode == 3 && !(instance is null && IsAmbiguous(e.Message)))
                {
                    // Not open yet, or between the descriptor a reload removes and the one it
                    // writes. Several Editors to choose from is the one refusal waiting cannot fix.
                    why = e.Message;

                    if (gaveUp?.Invoke() is { } reason)
                    {
                        context.Err.WriteLine(reason);
                        return 1;
                    }

                    await Task.Delay(pollIntervalMs, deadline.Token);
                    continue;
                }

                try
                {
                    var health = await context.Client.GetAsync(instance, "/health", deadline.Token);

                    if (health.IsError)
                    {
                        hold = null;
                        why = health.ErrorMessage ?? "The Editor refused the request.";
                    }
                    else
                    {
                        // Assigned only once the round has a verdict: the deadline can cancel the
                        // compile_status read, and what the previous round found is then what
                        // the wait reports.
                        var found = EditorHold.From(health.Result);

                        if (found is null)
                        {
                            var state = await Settled(context, instance, deadline.Token);

                            if (state.Ready)
                            {
                                return Ready(context, instance, health.Result, waited.Elapsed, raw);
                            }

                            found = state.Hold;
                            why = state.Why;
                        }

                        hold = found;
                    }
                }
                catch (UnityError e)
                {
                    // The listener is down while the domain reloads, which is what is being waited out.
                    hold = null;
                    why = e.Message;

                    if (gaveUp?.Invoke() is { } reason)
                    {
                        context.Err.WriteLine(reason);
                        return 1;
                    }
                }

                // A dialog is the one thing that will not pass, so it is said while there is
                // still time to answer it rather than only when the wait gives up.
                if (hold is { Kind: "dialog" } && hold.Message != announced)
                {
                    context.Err.WriteLine(hold.Message);
                    announced = hold.Message;
                }

                await Task.Delay(pollIntervalMs, deadline.Token);
            }
        }
        catch (OperationCanceledException) when (!context.Cancellation.IsCancellationRequested)
        {
        }

        if (instance is null)
        {
            context.Err.WriteLine($"No Editor to wait for appeared within {Format(timeout)}s. {why}");
            return 3;
        }

        if (hold is not null)
        {
            if (hold.Message == announced)
            {
                context.Err.WriteLine($"error [{hold.Code}]: still waiting on that dialog after {Format(timeout)}s.");
                return hold.ExitCode;
            }

            return EditorHold.Report(context, hold);
        }

        context.Err.WriteLine($"The Editor was not ready after {Format(timeout)}s. {why}");
        return EditorHold.TimedOut;
    }

    private readonly record struct State(bool Ready, EditorHold.Finding? Hold, string? Why);

    /// <summary>Whether a call that needs the main thread comes straight back saying nothing is in progress.</summary>
    private static async Task<State> Settled(CommandContext context, InstanceDescriptor instance, CancellationToken cancellation)
    {
        var status = await context.Client.SendAsync(
            instance, HttpMethod.Post, "/tools/compile_status", "{}", Idempotency.Safe, cancellation);

        if (status.IsError)
        {
            return new State(false, null, status.ErrorMessage ?? "compile_status failed.");
        }

        var result = status.Result as JsonObject;

        // Answered with a job: the main thread did not get to it within the sync window.
        if (Text(result?["state"]) == "running")
        {
            return new State(false, null, "The Editor's main thread has not got to the request yet.");
        }

        var compiling = Flag(result?["isCompiling"]);
        var importing = Flag(result?["isUpdating"]);

        return compiling || importing
            ? new State(false, EditorHold.Compiling(importing && !compiling), null)
            : new State(true, null, null);
    }

    private static int Ready(CommandContext context, InstanceDescriptor instance, JsonNode? health, TimeSpan waited, bool raw)
    {
        if (raw)
        {
            JsonOutput.Print(context.Out, health, context.Indented);
            return 0;
        }

        var ready = new JsonObject
        {
            ["ready"] = true,
            ["project"] = instance.ProjectName,
            ["unity"] = Text((health as JsonObject)?["unity"]) ?? instance.UnityVersion,
            ["waitedSec"] = Math.Round(waited.TotalSeconds, 1),
        };

        if (instance.Headless)
        {
            ready["headless"] = true;
        }

        JsonOutput.Print(context.Out, ready, context.Indented);
        return 0;
    }

    /// <summary>Whether a refusal to pick an Editor is about there being too many, which no wait changes.</summary>
    public static bool IsAmbiguous(string message) =>
        message.Contains("Several Editors", StringComparison.Ordinal)
        || message.Contains("more than one", StringComparison.OrdinalIgnoreCase);

    internal static double Seconds(string? value, double fallback)
    {
        if (value is null)
        {
            return fallback;
        }

        if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
            || !double.IsFinite(parsed) || parsed <= 0 || parsed > int.MaxValue / 1000)
        {
            throw new CliException(
                $"--timeout expects a positive number of seconds, at most {int.MaxValue / 1000}, not '{value}'.", 2);
        }

        return parsed;
    }

    private static string? Text(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static bool Flag(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<bool>(out var on) && on;

    private static string Format(double seconds) => seconds.ToString("0.###", CultureInfo.InvariantCulture);
}
