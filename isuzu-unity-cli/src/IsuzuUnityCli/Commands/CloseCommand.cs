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
        ParsedArgs parsed, CommandContext context, Func<int, bool>? isAlive = null, int pollIntervalMs = 250)
    {
        isAlive ??= ProcessLiveness.IsAlive;
        var timeout = WaitCommand.Seconds(parsed.Option("timeout"), 120);
        var instance = Target(parsed, context);

        // Asked first: a request queued behind a dialog would close the Editor later, unannounced.
        if (await EditorHold.Read(context, instance) is { } hold)
        {
            return EditorHold.Report(context, hold);
        }

        var waited = Stopwatch.StartNew();
        bool Gone() => instance.Pid > 0
            ? !isAlive(instance.Pid)
            : Published(context, ProjectKey.Of(instance.ProjectPath)) is null;

        try
        {
            var reply = await context.Client.PostAsync(
                instance,
                "/tools/editor_quit",
                new JsonObject { ["discard"] = parsed.HasFlag("discard") },
                context.Cancellation);

            if (reply.IsError)
            {
                throw new UnityError(reply.ErrorCode ?? "", reply.ErrorMessage ?? "The Editor refused to close.");
            }
        }
        catch (UnityError e) when (e.Code == "tool_not_found")
        {
            context.ReportError(e.Code, "The package in this project is too old to be closed from here. Update it, or close Unity by hand.");
            return 1;
        }
        catch (UnityError e) when (e.Code == "editor_exited")
        {
            // Unity went before the reply did.
        }

        while (!Gone())
        {
            if (waited.Elapsed.TotalSeconds >= timeout)
            {
                context.Err.WriteLine(
                    $"Unity was asked to close and is still running after {timeout:0.###}s (pid {instance.Pid}). It was not killed.");
                return EditorHold.TimedOut;
            }

            await Task.Delay(pollIntervalMs, context.Cancellation);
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

    private static InstanceDescriptor? Published(CommandContext context, string? key) =>
        context.ReadDescriptors().FirstOrDefault(d => ProjectKey.Of(d.ProjectPath) == key);

    private static InstanceDescriptor Target(ParsedArgs parsed, CommandContext context)
    {
        if (parsed.Positional.Count == 0 && parsed.Option("project") is not null)
        {
            return context.ResolveInstance(parsed, exactOnly: true);
        }

        var root = OpenCommand.ProjectRoot(parsed, context);

        return Published(context, ProjectKey.Of(root))
            ?? throw new CliException($"No running Editor that answers has {root} open.", 3);
    }
}
