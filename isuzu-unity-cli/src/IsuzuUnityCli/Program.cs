using System.Reflection;
using System.Text;
using IsuzuUnityCli.Cli;
using IsuzuUnityCli.Commands;
using IsuzuUnityCli.Http;

namespace IsuzuUnityCli;

public static class Program
{
    public static async Task<int> Main(string[] argv)
    {
        StageTrace.Mark("main");
        Console.OutputEncoding = new UTF8Encoding(false);

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };

        // A terminal gets indentation because a person is reading it; a pipe or a redirect,
        // which is how an agent reads it, gets the packed form. --compact forces packed anywhere.
        var indented = !Console.IsOutputRedirected
            && !ArgParser.Parse(argv).HasFlag("compact");

        var context = new CommandContext { Cancellation = cts.Token, Indented = indented };
        return await Run(argv, context);
    }

    public static async Task<int> Run(string[] argv, CommandContext context)
    {
        var parsed = ArgParser.Parse(argv);
        StageTrace.Mark("parsed");

        if (parsed.HasFlag("version"))
        {
            context.Out.WriteLine(Version());
            return 0;
        }

        try
        {
            if (parsed.HasFlag("help") || parsed.Command.Length == 0 || parsed.Command == "help")
            {
                return await Help(parsed, context);
            }

            RefuseMissingValues(parsed);
            // 'call' forwards what it does not recognise to the tool, which refuses what it does
            // not declare. Every other command consumes its options itself and had nowhere to put
            // a misspelling, so it dropped it: 'setup --agnet codex' reads as no --agent at all,
            // and --agent defaults to every installed agent — writing to configs the caller never
            // named, under a reply that reads like success.
            if (parsed.Rest.Count > 0 && parsed.Command != "open")
            {
                throw new CliException($"'{parsed.Command}' takes nothing after '--'. Only 'open' does, for Unity.", 2);
            }

            if (parsed.Command != "call")
            {
                RefuseUnknownOptions(parsed);
            }

            int code;

            switch (parsed.Command)
            {
                case "projects":
                    code = ProjectsCommand.Run(parsed, context);
                    break;
                case "tools":
                    code = await ToolsCommand.Run(parsed, context);
                    break;
                case "call":
                    code = await CallCommand.Run(parsed, context);
                    break;
                case "verify":
                    code = await VerifyCommand.Run(parsed, context);
                    break;
                case "health":
                    code = await HealthCommand.Run(parsed, context);
                    break;
                case "jobs":
                    code = await JobsCommand.Run(parsed, context);
                    break;
                case "wait":
                    code = await WaitCommand.Run(parsed, context);
                    break;
                case "open":
                    code = await OpenCommand.Run(parsed, context);
                    break;
                case "close":
                    code = await CloseCommand.Run(parsed, context);
                    break;
                case "gpu":
                    code = await GpuCommand.Run(parsed, context);
                    break;
                case "profile-diff":
                    code = ProfileDiffCommand.Run(parsed, context);
                    break;
                case "test-results":
                    code = TestResultsCommand.Run(parsed, context);
                    break;
                case "mcp-stdio":
                    code = await McpStdioCommand.Run(parsed, context);
                    break;
                case "setup":
                    code = SetupCommand.Run(parsed, context);
                    break;
                case "doctor":
                    code = DoctorCommand.Run(parsed, context);
                    break;
                case "uninstall":
                    code = UninstallCommand.Run(parsed, context);
                    break;
                case "update":
                    code = await UpdateCommand.Run(parsed, context);
                    break;
                case "upgrade":
                    code = await UpgradeCommand.Run(parsed, context);
                    break;
                default:
                    context.Err.WriteLine($"Unknown command '{parsed.Command}'.");
                    context.Err.WriteLine();
                    context.Err.WriteLine(Usage.Text);
                    return 1;
            }

            // After the command, so it is the last line the reader sees rather than something
            // that pushes the answer up the terminal. doctor, update and upgrade say it themselves
            // in more detail, and saying it twice reads as two different releases.
            if (parsed.Command is not ("doctor" or "update" or "upgrade"))
            {
                context.ReportNewRelease();
            }

            return code;
        }
        catch (CliException e)
        {
            context.Err.WriteLine(e.Message);
            return e.ExitCode;
        }
        catch (UnityError e)
        {
            context.ReportError(e.Code, e.Message);

            if (parsed.Command == "call" && e.Code == "invalid_params" && parsed.Option("timeout") is not null)
            {
                context.Err.WriteLine(
                    "To wait longer for a call that keeps running, use --wait-timeout <seconds> (120 by default).");
            }

            return 1;
        }
        catch (OperationCanceledException) when (context.Cancellation.IsCancellationRequested)
        {
            context.Err.WriteLine("interrupted");
            return 130;
        }
    }

    /// <summary>Prints what a command takes, or for <c>call &lt;tool&gt;</c> what the tool takes.</summary>
    private static async Task<int> Help(ParsedArgs parsed, CommandContext context)
    {
        var asked = parsed.Command == "help" ? parsed.Positional : parsed.Positional.Prepend(parsed.Command).ToList();
        var command = asked.Count > 0 ? asked[0] : "";

        if (command == "call" && asked.Count > 1)
        {
            var arguments = new List<string> { "tools", asked[1] };

            if (parsed.Option("project") is { } project)
            {
                arguments.AddRange(["--project", project]);
            }

            try
            {
                var code = await ToolsCommand.Run(ArgParser.Parse(arguments), context);

                if (code == 0)
                {
                    context.Out.WriteLine(
                        "'isuzu-unity-cli call --help' lists what call itself takes, --wait-timeout <seconds> among it.");
                }

                return code;
            }
            catch (CliException e) when (e.ExitCode == 3)
            {
                context.Err.WriteLine($"The arguments of {asked[1]} come from the Editor. {e.Message}");
            }
        }

        var options = OptionsPerCommand.TryGetValue(command, out var accepted) ? accepted : [];
        context.Out.WriteLine(Usage.For(command, options) ?? Usage.Text);
        return 0;
    }

    /// <summary>What each command accepts, beyond the three every command takes.</summary>
    /// <remarks>
    /// CliOnlyOptions cannot stand in for this: it says which options are not forwarded to a
    /// tool, which is a different question and leaves out verify's own eight. Listing them per
    /// command is also what makes the refusal useful — telling someone who mistyped a doctor
    /// option that --group exists sends them somewhere doctor does not go.
    /// </remarks>
    private static readonly IReadOnlyDictionary<string, string[]> OptionsPerCommand =
        new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["projects"] = new[] { "raw" },
            ["tools"] = new[] { "group", "project", "raw", "search", "long" },
            ["verify"] = new[]
            {
                "project", "no-compile", "test", "test-mode", "assembly", "filter", "category",
                "baseline", "timeout", "logs", "raw",
            },
            ["health"] = new[] { "project", "raw" },
            ["jobs"] = new[] { "project", "raw", "wait", "timeout" },
            ["wait"] = new[] { "project", "raw", "timeout" },
            ["open"] = new[] { "project", "raw", "timeout", "headless" },
            ["close"] = new[] { "project", "timeout", "discard" },
            ["gpu"] = new[] { "wait", "below", "free-memory", "free-commit", "adapter", "timeout" },
            ["profile-diff"] = new[] { "by", "top", "before", "after" },
            ["test-results"] = new[] { "filter", "baseline", "known", "expect", "raw" },
            ["mcp-stdio"] = new[] { "project", "group", "exclude", "read-only" },
            ["setup"] = new[] { "agent", "client", "mcp", "scope", "group", "no-skill", "project" },
            ["doctor"] = new[] { "fix" },
            ["uninstall"] = new[] { "yes", "no-skill" },
            ["update"] = new[] { "project", "release", "dry-run" },
            ["upgrade"] = new[] { "release" },
        };

    /// <summary>Options every command takes.</summary>
    private static readonly string[] AlwaysAccepted = { "help", "version", "compact" };

    private static void RefuseMissingValues(ParsedArgs parsed)
    {
        var required = parsed.Command == "call"
            ? new[] { "project", "json", "file", "args-file", "wait-timeout" }
            : parsed.Command switch
            {
                "tools" => new[] { "project", "group", "search" },
                "verify" => new[] { "project", "test-mode", "assembly", "filter", "category", "baseline", "timeout", "logs" },
                "health" => new[] { "project" },
                "jobs" => new[] { "project", "timeout" },
                "wait" or "open" or "close" => new[] { "project", "timeout" },
                "gpu" => new[] { "below", "free-memory", "free-commit", "adapter", "timeout" },
                "profile-diff" => new[] { "by", "top", "before", "after" },
                "test-results" => new[] { "filter", "baseline", "known", "expect" },
                "mcp-stdio" => new[] { "project", "group", "exclude" },
                "setup" => new[] { "agent", "client", "scope", "project" },
                "update" => new[] { "project", "release" },
                "upgrade" => new[] { "release" },
                _ => Array.Empty<string>(),
            };
        var missing = required.Where(parsed.HasFlag).ToArray();
        if (missing.Length > 0)
            throw new CliException("An option value is required for " + string.Join(", ", missing.Select(name => "--" + name)) + ".", 2);
    }

    /// <summary>Refuses an option the named command does not have.</summary>
    /// <remarks>
    /// The parser keeps every <c>--name</c> it sees so that 'call' can hand the ones it does not
    /// own to the tool. For the other commands there is no such destination, and a dropped option
    /// is worse than a refused one: 'setup --agnet codex' reads as no --agent at all, and --agent
    /// defaults to every installed agent — so it writes to configs the caller never named, and
    /// says nothing about having done so.
    /// </remarks>
    private static void RefuseUnknownOptions(ParsedArgs parsed)
    {
        if (!OptionsPerCommand.TryGetValue(parsed.Command, out var accepted))
        {
            return;
        }

        var known = new HashSet<string>(accepted, StringComparer.Ordinal);
        known.UnionWith(AlwaysAccepted);

        var unknown = parsed.Options.Keys
            .Concat(parsed.Flags)
            .Where(name => !known.Contains(name))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        if (unknown.Count == 0)
        {
            return;
        }

        var takes = accepted.Length == 0
            ? "no options of its own"
            : string.Join(", ", accepted.OrderBy(n => n, StringComparer.Ordinal).Select(n => "--" + n));

        throw new CliException(
            $"Unknown option{(unknown.Count > 1 ? "s" : string.Empty)} "
            + string.Join(", ", unknown.Select(name => "--" + name))
            + $" for '{parsed.Command}'. It takes {takes}.",
            2);
    }

    public static string Version()
    {
        var informational = typeof(Program).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;

        if (string.IsNullOrEmpty(informational))
        {
            return typeof(Program).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
        }

        var plus = informational.IndexOf('+');
        return plus > 0 ? informational.Substring(0, plus) : informational;
    }
}
