using System.Diagnostics;
using System.Text.Json.Nodes;
using IsuzuUnityCli.Cli;
using IsuzuUnityCli.Discovery;
using IsuzuUnityCli.Http;

namespace IsuzuUnityCli.Commands;

/// <summary>Closes the Editor that has a project open, and returns once Unity has gone.</summary>
/// <remarks>
/// The project has to be named or be the one around the working directory. Every other command falls
/// back to the only Editor running, which here would close whatever someone happens to have open.
/// </remarks>
public static class CloseCommand
{
    public static async Task<int> Run(
        ParsedArgs parsed,
        CommandContext context,
        Func<int, bool>? isAlive = null,
        int pollIntervalMs = 250,
        int askAgainMs = 2000)
    {
        isAlive ??= ProcessLiveness.IsAlive;
        var timeout = WaitCommand.Seconds(parsed.Option("timeout"), 120);
        var instance = Target(parsed, context);
        var waited = Stopwatch.StartNew();

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(context.Cancellation);
        deadline.CancelAfter(TimeSpan.FromSeconds(timeout));

        // Asked first: a request queued behind a dialog would close the Editor later, unannounced.
        if (await EditorHold.Read(context, instance, (int)Math.Min(2000, timeout * 1000)) is { } hold)
        {
            return EditorHold.Report(context, hold);
        }

        var answered = false;
        bool Gone() => instance.Pid > 0
            ? !isAlive(instance.Pid)
            : Published(context, ProjectKey.Of(instance.ProjectPath)) is null;

        try
        {
            try
            {
                await Ask(context, instance, parsed.HasFlag("discard"), deadline.Token);
            }
            catch (UnityError e) when (e.Code == "editor_exited")
            {
                // Unity went before the reply did.
            }

            answered = true;
            var asked = Stopwatch.StartNew();

            while (!Gone())
            {
                await Task.Delay(pollIntervalMs, deadline.Token);

                // The Editor looks for unsaved work once more after it has replied. When that stops it,
                // asking again is what brings back the reason.
                if (asked.ElapsedMilliseconds >= askAgainMs && !Gone())
                {
                    await AskAgain(context, instance, parsed.HasFlag("discard"), askAgainMs, deadline.Token);
                    asked.Restart();
                }
            }
        }
        catch (OperationCanceledException) when (!context.Cancellation.IsCancellationRequested)
        {
            context.Err.WriteLine(answered
                ? $"Unity was asked to close and is still running after {timeout:0.###}s (pid {instance.Pid}). It was not killed."
                : $"The Editor did not answer within {timeout:0.###}s (pid {instance.Pid}). It may still close if the request reached it.");
            return EditorHold.TimedOut;
        }
        catch (UnityError e) when (e.Code == "tool_not_found")
        {
            context.ReportError(e.Code, "The package in this project is too old to be closed from here. Update it, or close Unity by hand.");
            return 1;
        }

        JsonOutput.Print(
            context.Out,
            new JsonObject
            {
                ["closed"] = true,
                ["project"] = instance.ProjectName,
                ["waitedSec"] = Math.Round(waited.Elapsed.TotalSeconds, 1),
            },
            context.Indented);
        return 0;
    }

    private static async Task Ask(
        CommandContext context, InstanceDescriptor instance, bool discard, CancellationToken cancellation)
    {
        var reply = await context.Client.PostAsync(
            instance, "/tools/editor_quit", new JsonObject { ["discard"] = discard }, cancellation);

        if (reply.IsError)
        {
            throw new UnityError(reply.ErrorCode ?? "", reply.ErrorMessage ?? "The Editor refused to close.");
        }
    }

    /// <summary>Throws only a refusal. An Editor on its way out answers with anything else, or not at all.</summary>
    private static async Task AskAgain(
        CommandContext context, InstanceDescriptor instance, bool discard, int limitMs, CancellationToken cancellation)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        limit.CancelAfter(limitMs);

        try
        {
            await Ask(context, instance, discard, limit.Token);
        }
        catch (UnityError e) when (e.Code != "conflict")
        {
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
        }
    }

    private static InstanceDescriptor? Published(CommandContext context, string? key) =>
        context.ReadDescriptors().FirstOrDefault(d => ProjectKey.Of(d.ProjectPath) == key);

    private static InstanceDescriptor Target(ParsedArgs parsed, CommandContext context)
    {
        // Elsewhere an empty name means the Editor at hand. Here it is a variable that was not set.
        if (parsed.Positional.Append(parsed.Option("project")).Any(
            given => given is not null && (string.IsNullOrWhiteSpace(given) || InstanceResolver.IsUnexpanded(given))))
        {
            throw new CliException("The project to close is empty. Pass its folder, or leave it out inside the project.", 2);
        }

        if (parsed.Positional.Count == 0 && parsed.Option("project") is not null)
        {
            return context.ResolveInstance(parsed, exactOnly: true);
        }

        var root = OpenCommand.ProjectRoot(parsed, context);

        // RefreshInstance refuses when several descriptors name the folder and more than one answers.
        return Published(context, ProjectKey.Of(root)) is { } found
            ? context.RefreshInstance(found)
            : throw new CliException($"No running Editor that answers has {root} open.", 3);
    }
}
