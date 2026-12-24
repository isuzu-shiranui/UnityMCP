using IsuzuUnityCli.Cli;
using IsuzuUnityCli.Discovery;

namespace IsuzuUnityCli.Commands;

/// <summary>Opens a project in the Unity version it was saved with, and waits until it would answer a call.</summary>
public static class OpenCommand
{
    /// <summary>What the command touches on the machine, so a test starts no Editor.</summary>
    public sealed record Host(
        Func<IReadOnlyDictionary<string, string>> Installed,
        Func<string, bool> HoldsOpen,
        Func<string, string, bool, IReadOnlyList<string>, int> Start,
        Func<int, bool> IsAlive);

    private static readonly Host Machine = new(
        UnityEditors.Installed, UnityEditors.HoldsOpen, UnityEditors.Start, ProcessLiveness.IsAlive);

    public static async Task<int> Run(
        ParsedArgs parsed, CommandContext context, Host? host = null, int pollIntervalMs = 250)
    {
        host ??= Machine;
        var root = ProjectRoot(parsed, context);
        var headless = parsed.HasFlag("headless");
        RefuseOwnArguments(parsed.Rest, headless);
        var key = ProjectKey.Of(root);

        // A first import runs for minutes, so this waits longer than 'wait' does.
        var timeout = parsed.Option("timeout") ?? "600";
        WaitCommand.Seconds(timeout, 0);
        var arguments = new List<string> { "wait", "--project", root, "--timeout", timeout };

        if (parsed.HasFlag("raw"))
        {
            arguments.Add("--raw");
        }

        var wait = ArgParser.Parse(arguments);

        if (context.ReadDescriptors().FirstOrDefault(d => ProjectKey.Of(d.ProjectPath) == key) is { } running)
        {
            if (running.Headless != headless)
            {
                context.Err.WriteLine(running.Headless
                    ? "This project is already open headless, so there is no window. 'isuzu-unity-cli close' closes it."
                    : "This project is already open with a window, and that Editor is used.");
            }

            if (parsed.Rest.Count > 0)
            {
                context.Err.WriteLine("This project is already open, so the arguments after '--' have no effect.");
            }

            return await WaitCommand.Run(wait, context, pollIntervalMs);
        }

        if (host.HoldsOpen(root))
        {
            throw new CliException(
                $"{root} is already open in an Editor that has not started the Unity MCP server. It may still be "
                + "starting ('isuzu-unity-cli wait' waits for it), or the server is off in Preferences.", 3);
        }

        var package = PackageInstall.Read(root);

        if (package.Channel == PackageChannel.Absent)
        {
            throw new CliException(
                $"{root} does not have the package {PackageInstall.PackageId}, so its Editor would never answer. "
                + "Add the package first.", 2);
        }

        if (headless && !UnityEditors.AnswersHeadless(root, package))
        {
            throw new CliException(
                $"The package in {root} is older than --headless, so that Editor would never answer. "
                + "Update the package, or open the project without --headless.", 2);
        }

        var version = UnityEditors.VersionOf(root)
            ?? throw new CliException($"ProjectSettings/ProjectVersion.txt in {root} names no Unity version.", 2);
        var installed = host.Installed();

        if (!installed.TryGetValue(version, out var executable))
        {
            // Another version is never picked instead: opening the project in it converts the project.
            var others = installed.Count == 0
                ? "none"
                : string.Join(", ", installed.Keys.OrderBy(name => name, StringComparer.Ordinal));
            throw new CliException(
                $"{root} needs Unity {version}, which is not installed. Installed: {others}.", 3);
        }

        var pid = host.Start(executable, root, headless, parsed.Rest);
        var log = headless ? UnityEditors.HeadlessLog(root) : "its Editor.log";
        context.Err.WriteLine(headless
            ? $"Opening {root} in Unity {version} without a window (pid {pid}, log {log})."
            : $"Opening {root} in Unity {version}.");

        return await WaitCommand.Run(
            wait,
            context,
            pollIntervalMs,
            gaveUp: () => pid > 0 && !host.IsAlive(pid)
                ? $"Unity closed before its server started. The end of {log} says why."
                  + (headless ? CompileErrors(log) : "")
                : null);
    }

    /// <summary>Refuses the Unity arguments that would undo what this command does.</summary>
    private static void RefuseOwnArguments(IReadOnlyList<string> arguments, bool headless)
    {
        foreach (var argument in arguments)
        {
            var reason = argument.ToLowerInvariant() switch
            {
                "-projectpath" or "-createproject" => "the project is the folder given to 'open'",
                "-batchmode" => "use --headless, which also starts the server",
                "-quit" => "Unity would close before it answers",
                "-logfile" when headless => $"a headless Editor logs to {UnityEditors.HeadlessLog("<project>")}",
                _ => null,
            };

            if (reason is not null)
            {
                throw new CliException($"'open' does not take {argument}: {reason}.", 2);
            }
        }
    }

    /// <summary>The compile errors in the log, since Unity does not start in batchmode while there are any.</summary>
    private static string CompileErrors(string log)
    {
        try
        {
            using var stream = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            var errors = new List<string>();

            while (reader.ReadLine() is { } line)
            {
                if (line.Contains(": error CS", StringComparison.Ordinal) && !errors.Contains(line))
                {
                    errors.Add(line);
                }
            }

            return errors.Count == 0
                ? ""
                : $"\nUnity does not open headless while scripts do not compile ({errors.Count} errors):\n"
                  + string.Join('\n', errors.Take(10));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }

    internal static string ProjectRoot(ParsedArgs parsed, CommandContext context)
    {
        if (parsed.Positional.Count > 1 || (parsed.Positional.Count == 1 && parsed.Option("project") is not null))
        {
            throw new CliException($"'{parsed.Command}' takes one project folder.", 2);
        }

        var given = parsed.Positional.Count == 1 ? parsed.Positional[0] : parsed.Option("project");

        if (given is null)
        {
            return InstanceResolver.UnityProjectAround(context.WorkingDirectory)
                ?? throw new CliException(
                    "The working directory is not inside a Unity project. Pass its folder: "
                    + $"isuzu-unity-cli {parsed.Command} <folder>", 2);
        }

        var path = Path.GetFullPath(given, context.WorkingDirectory);

        return InstanceResolver.UnityProjectAround(path) is { } root && ProjectKey.Of(root) == ProjectKey.Of(path)
            ? root
            : throw new CliException($"{path} is not a Unity project folder.", 2);
    }
}
