namespace IsuzuUnityCli.Cli;

public static class Usage
{
    /// <summary>What one command does and takes, or null when there is no such command.</summary>
    /// <param name="options">The options the command takes, for one that has no section of its own.</param>
    public static string? For(string command, IReadOnlyList<string> options)
    {
        var lines = Text.Split('\n').Select(line => line.TrimEnd('\r')).ToList();
        var start = lines.FindIndex(line => line.StartsWith($"  {command} ", StringComparison.Ordinal));

        if (command.Length == 0 || start < 0)
        {
            return null;
        }

        var shown = new List<string> { lines[start] };
        shown.AddRange(lines.Skip(start + 1).TakeWhile(line => line.StartsWith("   ", StringComparison.Ordinal)));
        shown.Add("");
        var described = shown.Count;
        var name = command.ToUpperInvariant();
        var inside = false;

        foreach (var line in lines)
        {
            if (line.Length > 0 && line[0] != ' ')
            {
                inside = line.StartsWith(name + " ", StringComparison.Ordinal)
                    || line.Contains($" AND {name} ", StringComparison.Ordinal);
            }

            if (inside)
            {
                shown.Add(line);
            }
        }

        if (shown.Count == described && options.Count > 0)
        {
            shown.Add("  Takes " + string.Join(", ", options.Select(option => "--" + option)));
        }

        if (shown[^1].Length > 0)
        {
            shown.Add("");
        }

        shown.Add("'isuzu-unity-cli --help' lists every command and the options they share.");
        return string.Join(Environment.NewLine, shown);
    }

    public const string Text = """
        isuzu-unity-cli - drive a running Unity Editor from the terminal

        USAGE
          isuzu-unity-cli <command> [options]

        COMMANDS
          projects                       List Editors that are currently running
          tools [name...]                List tool names by group, or show the named tools'
                                         arguments. --search <words> finds a tool by what it
                                         does, --long lists every description, --raw prints JSON
          call <tool> [args]             Invoke a tool
          verify                         Recompile, optionally run the tests, read the console,
                                         and answer with one exit code
          health                         Show the Editor's server status
          jobs [id]                      List background jobs, show one, or wait for one to end
          wait                           Return once the Editor is open and would answer a call:
                                         not compiling, not importing, not held by a dialog
          open [folder]                  Open a project in the Unity version it was saved with and
                                         return once it would answer a call. Without a folder,
                                         the project around the working directory. --headless
                                         opens it without a window
          close [folder]                 Close the Editor that has a project open and return once
                                         Unity has gone. Refuses over unsaved changes
          gpu                            Show how busy the graphics cards are and which processes
                                         use them, or wait until they are free. Windows only
          profile-diff <before> <after>  Compare two measurements McpSnippet.Measure saved, largest
                                         change first, and mark what is within the noise
          test-results <file>...         Show what failed and why in the XML files Unity's own
                                         -runTests wrote. Needs no Editor
          mcp-stdio                      Bridge stdio to the Editor's MCP endpoint (for MCP clients)

          setup                          Register with an MCP client and install the skill
          doctor                         Show what is installed, where, and what is stale
          uninstall                      Remove everything this tool put on the machine
          update                         Bring the CLI and every project's package to the newest
                                         release. The two ship as one version
          upgrade                        Replace this executable with the latest release

        CALL ARGUMENTS
          --json '<object>'              Arguments as one JSON object
          --<name> <value>               Individual argument. Naming one twice sends a list, which
                                         is how an array is typed where quotes do not survive:
                                         --paths one --paths two
          --<name>.<field> <value>       One field of an object argument: --values.speed 45
          --args-file <path>             Arguments as a JSON object in a file; options win
          --file <path>                  For execute_code: read the snippet from a file and
                                         send it base64-encoded, so nothing can mangle it.
                                         --file - reads it from standard input
          --bare                         For execute_code: print only the returned value, a
                                         string without quotes or escapes. Anything else the
                                         snippet reported, its log output included, goes to
                                         stderr, and a failure prints nothing on stdout
          --no-wait                      Return the first answer. By default a call waits for
                                         play mode to finish changing, for a job to end and
                                         for the compile asset_refresh started
          --wait-timeout <seconds>       How long that wait lasts (60 for play mode, 120 for a
                                         job, 300 for a compile); running out exits 4 while the work goes on, 5
                                         when a dialog is waiting for an answer, 6 when the
                                         Editor is compiling, importing or inside another call

        OPTIONS
          --project <name>               Which Editor to use; needed when several are running.
                                         Either the product name or the project folder the
                                         window title shows; a unique part of either will do
          --raw                          Print the response envelope instead of just the result
          --compact                      Print JSON without indentation. Already the default when
                                         output is piped or redirected, which is how an agent
                                         reads it; this forces it in a terminal too
          --version                      Show the version
          -h, --help                     Show this help. After a command, only what that command
                                         takes; after call <tool>, the arguments of the tool

        TOOLS AND MCP-STDIO OPTIONS
          --group <g>[,<g>]              Only these groups: diagnostics, authoring, rendering,
                                         timeline, build, code, input. On mcp-stdio it narrows
                                         what the client is offered, which it otherwise pays for
                                         on every request: every tool together is about 43,000 tokens
                                         and diagnostics alone is about 11,000

        MCP-STDIO OPTIONS
          --exclude <tool>[,<tool>]      Tools the client is neither offered nor allowed to call.
                                         * stands for any run of characters: execute_*,*_delete
          --read-only                    Only the tools that change nothing

        VERIFY OPTIONS
          --no-compile                   Skip the compile step
          --test                         Also run a test suite
          --test-mode edit|play          Which suite; defaults to edit
          --assembly <name>              Restrict the run to one test assembly
          --filter <regex>               Restrict the run to matching test names
          --category <name>              Restrict the run to one NUnit category
          --baseline <file>              Fail only on tests that did not already fail in this
                                         file, which an earlier verify --test --raw printed
          --timeout <seconds>            Give up after this long; defaults to 300
          --logs <n>                     How many console errors to report; defaults to 20
          --raw                          Print the JSON summary instead of the short report

          Exit codes: 0 verified, 1 compile or tests failed, 2 an option is wrong, 3 no
          Editor or an ambiguous one, 4 timed out, 5 timed out on a dialog, 6 timed out
          on a busy Editor. Console errors are reported but never fail the run, because
          entries from earlier in the session linger.

        JOBS OPTIONS
          --wait                         Poll until the job ends and print only its last answer.
                                         Needs an id. What holds the Editor up is reported on
                                         stderr while the wait lasts
          --timeout <seconds>            Give up waiting after this long; defaults to 300. The job
                                         itself keeps running in the Editor

          Exit codes: 0 the job completed, 1 it failed or was cancelled, 2 an option is wrong,
          3 no Editor or an ambiguous one, 4 the wait timed out, 5 it timed out on a dialog,
          6 it timed out on a busy Editor.

        WAIT OPTIONS
          --timeout <seconds>            Give up after this long; defaults to 300. An Editor that
                                         is not open yet is waited for as well
          --raw                          Print the Editor's health report instead of the summary

          Exit codes: 0 ready, 2 an option is wrong, 3 no Editor appeared or several to choose
          from, 4 not ready in time, 5 a dialog is waiting for an answer (stderr names it, and
          editor_dialog_press answers it), 6 still compiling, importing or inside a call.

        OPEN OPTIONS
          --headless                     Open without a window. There is no Scene view or panel to
                                         capture; the game view renders. Close it when done
          -- <arguments>                 Pass everything after the dashes to Unity
          --timeout <seconds>            Give up waiting after this long; defaults to 600. Unity
                                         stays open
          --raw                          Print the Editor's health report instead of the summary

          An Editor that already has the project open is waited for, not started again. Exit
          codes are those of wait, plus 1 when Unity closed before it was ready and 3 when the
          version the project needs is not installed.

        CLOSE OPTIONS
          --discard                      Close although there are unsaved changes, and lose them
          --timeout <seconds>            Give up waiting after this long; defaults to 120. Unity
                                         is never killed

          The project is the folder, --project, or the one around the working directory. The only
          Editor running is not taken for it. Exit codes: 0 closed, 1 refused, 2 an option is
          wrong or no project was named, 3 no Editor has it open, 4 still running, 5 a dialog is
          waiting for an answer, 6 compiling, importing or inside a call.

        GPU OPTIONS
          --wait                         Return once every card is free, over 5 readings a second
                                         apart. It needs no Editor, so it goes before open
          --below <percent>              Free means a load under this; defaults to 20
          --free-memory <MB>             Free also means this much dedicated memory left
          --free-commit <MB>             Free also means the machine can still commit this much
                                         memory: what the Editor about to open will use
          --adapter <name>               Only the cards whose name contains this
          --timeout <seconds>            Give up waiting after this long; defaults to 300

          The load is that of the busiest engine, as in Task Manager. Exit codes: 0 shown or
          free, 1 the counters cannot be read, 2 an option is wrong, 4 still busy.

        PROFILE-DIFF OPTIONS
          --by self|total                Time without or with what a marker calls; defaults to self
          --top <n>                      How many markers to show; defaults to 20

          A file is what McpSnippet.Measure saved, or {"name": [ms, ms, ms]} with one value per
          lap. The values compared are medians over the laps. noiseMs is how far apart the laps
          of one file are, and withinNoise marks a change no larger than that.

        WHEN A WAIT RUNS OUT
          4                              Nothing visibly wrong; the work goes on. Wait again
          5  error [awaiting_dialog]     A dialog needs an answer. Waiting again never ends
          6  error [editor_busy]         Compiling, importing, or inside a call. Wait again

        ENVIRONMENT
          UNITY_MCP_STATE_DIR            Where the Editor writes its descriptors, when that is
                                         not a path this process would find on its own. Several
                                         may be given, separated the way PATH is. From WSL2 the
                                         Windows Editor writes to
                                         /mnt/c/Users/<you>/AppData/Local/UnityMCP
          UNITY_MCP_HOST                 Replaces 127.0.0.1 in the descriptor's endpoint. The
                                         Editor binds loopback only, so this reaches it only
                                         with a port proxy or mirrored networking in front of
                                         it; it is an escape hatch, not the usual setup.
          UNITY_MCP_TRACE                Any non-empty value prints stage timings on stderr,
                                         measured from the process start time the OS recorded.
          CLAUDE_CONFIG_DIR              Claude Code's configuration directory, in place of
                                         ~/.claude. setup, doctor and uninstall take both the
                                         skills directory and .claude.json from it.
          CODEX_HOME                     Codex's configuration directory, in place of ~/.codex,
                                         holding config.toml and the skills directory.

        TEST-RESULTS OPTIONS
          --filter <regex>               Only the tests whose full name matches, those that
                                         passed among them
          --baseline <file>              Fail only on tests that did not already fail in this
                                         earlier XML file. Repeat it for several files
          --known <file>                 Leave out the failures this file lists: one regular
                                         expression a line, and the reason after a #
          --expect <regex>               Fail unless a test that matches passed or failed.
                                         Repeat it for several
          --raw                          Print JSON, with messages and stack traces in full

        SETUP OPTIONS
          --agent <name>[,<name>]        Which agents to set up: claude-code, claude-desktop,
                                         codex, cursor, gemini, vscode. Defaults to every one
                                         found installed.
          --client <name>[,<name>]       Another spelling of --agent. If both are given, --agent
                                         is the one that counts.
          --mcp                          Also register the MCP server. Claude Code and Codex get
                                         the skill by default and the server only on request;
                                         the other agents have no skill mechanism and imply this.
          --scope user|project           Where the Claude Code entry goes. "project" writes
                                         .mcp.json in the Unity project and reads the token from
                                         $UNITY_MCP_TOKEN, so no token is committed.
          --group <g>[,<g>]              Register the MCP server narrowed to these tool groups;
                                         implies --mcp. Codex writes out every tool definition
                                         it is offered, so narrow it to code there
          --no-skill                     Do not install the skill

        DOCTOR OPTIONS
          --fix                          Reinstall stale skills and rewrite stale MCP entries

        UPDATE OPTIONS
          --project <name>               Only this project's package; otherwise every Editor that
                                         is running
          --release <tag>                Go to this release instead of the newest
          --dry-run                      Say what would change and change nothing

          Four of the six ways the package can be installed cannot be updated from here - a
          working copy, a folder under Packages/, and anything VCC or ALCOM manages. Those are
          named with the step that does move them.

        UPGRADE OPTIONS
          --release <tag>                Install this release instead of the newest, e.g. v4.1.1.
                                         The way back when a new one turns out to be broken.

        UNINSTALL OPTIONS
          --yes                          Actually remove, rather than listing what would be removed
          --no-skill                     Leave installed skills alone

        EXAMPLES
          isuzu-unity-cli setup
          isuzu-unity-cli setup --agent claude-code --mcp
          isuzu-unity-cli projects
          isuzu-unity-cli tools
          isuzu-unity-cli tools --group timeline,rendering
          isuzu-unity-cli tools compile_status
          isuzu-unity-cli verify
          isuzu-unity-cli verify --test --assembly UnityMCP.Editor.Tests
          isuzu-unity-cli call play_mode_status
          isuzu-unity-cli call console_read_logs --type error --limit 20
          isuzu-unity-cli call scene_browse_hierarchy --json '{"name":"Player","limit":5}'
          isuzu-unity-cli call execute_code --file snippet.cs --bare
          isuzu-unity-cli call asset_refresh
          isuzu-unity-cli jobs execute_code-3f2a-1 --wait
          isuzu-unity-cli wait --timeout 600
          isuzu-unity-cli open /work/MyGame
          isuzu-unity-cli open /work/MyGame --headless -- -desiredWorkerCount 2
          isuzu-unity-cli close /work/MyGame
          isuzu-unity-cli gpu --wait --free-memory 4000
          isuzu-unity-cli profile-diff Logs/before.json Logs/after.json
          isuzu-unity-cli profile-diff b1.json a1.json --before b2.json --after a2.json
          isuzu-unity-cli test-results Logs/tests_*.xml --baseline Logs/before.xml
          isuzu-unity-cli update --dry-run
          isuzu-unity-cli update
          isuzu-unity-cli doctor --fix
          isuzu-unity-cli uninstall --yes
        """;
}
