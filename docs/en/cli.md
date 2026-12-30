# CLI reference

This page covers every `isuzu-unity-cli` command, how a project is selected, the exit codes, and what the CLI puts on your machine. [Back to the README](../../README.en.md)

The CLI reads the descriptor file the Editor publishes. It therefore needs no port scan and no token handling.

## Commands

```bash
isuzu-unity-cli projects                 # Editors currently running
isuzu-unity-cli health                   # server state, queue depth, running jobs
isuzu-unity-cli tools                    # tool names, by group
isuzu-unity-cli tools <tool> [<tool>...] # the named tools' descriptions and arguments
isuzu-unity-cli tools --search <words>   # find a tool by name, description or argument
isuzu-unity-cli tools --group <name>     # filter by group (comma-separated for several)
isuzu-unity-cli mcp-stdio --group <name> # narrow what the MCP client is offered
isuzu-unity-cli mcp-stdio --exclude <t>  # take the named tools out (* is allowed)
isuzu-unity-cli mcp-stdio --read-only    # only the tools that change nothing
isuzu-unity-cli call <tool> [...]        # invoke a tool
isuzu-unity-cli verify [...]             # recompile, test and summarise in one call
isuzu-unity-cli jobs [id]                # list jobs, or report one by id
isuzu-unity-cli jobs <id> --wait         # poll until it ends, then print its last answer
isuzu-unity-cli open [<folder>]          # open a project in Unity and wait until it is ready
isuzu-unity-cli close [<folder>]         # close that project's Unity and wait until it has gone
isuzu-unity-cli wait [--timeout <s>]     # return once the Editor would answer a call
isuzu-unity-cli gpu [--wait]             # GPU load, memory and processes, or wait until it is free
isuzu-unity-cli profile-diff <a> <b>     # compare two measurements, largest change first
isuzu-unity-cli test-results <file>...   # what failed and why, from the XML -runTests wrote
isuzu-unity-cli setup [--mcp] [...]      # install the skill and register the MCP endpoint
isuzu-unity-cli doctor [--fix]           # what is installed, where, and what is stale
isuzu-unity-cli update [--dry-run]       # bring the CLI and every project's package up together
isuzu-unity-cli upgrade [--release vX]   # update the CLI
isuzu-unity-cli uninstall [--yes]        # list what would be removed, then remove it
isuzu-unity-cli mcp-stdio --project <n>  # stdio bridge for Claude Desktop
```

## call

```bash
isuzu-unity-cli call play_mode_status
isuzu-unity-cli call console_read_logs --type error --limit 20
isuzu-unity-cli call scene_browse_hierarchy --json '{"name":"Player","limit":5}'
isuzu-unity-cli call execute_code --file snippet.cs
isuzu-unity-cli call play_mode_status --project MyGame
isuzu-unity-cli call play_mode_status --raw          # the whole envelope, not just the result
```

Values are typed automatically. `--limit 20` sends a number. `--active_only true` sends a boolean. Naming the same option twice or more sends a list (`--paths one --paths two`), which is how an array is typed in a shell that eats quotes.

An object argument can be given in any of these ways:

- `--values.speed 45` sends `{"values":{"speed":45}}`. Only the first `.` acts as a separator, so the key of `--values.m_LocalPosition.x 2` is `m_LocalPosition.x`.
- `--args-file args.json` reads the arguments from a JSON object in a file, with or without a byte order mark. An option on the command line wins over the same key in the file.
- JSON whose values are all numbers, such as `--position '{x:1,y:0,z:2}'`, is rebuilt even after its double quotes are gone, because Windows PowerShell 5.1 strips them from arguments passed to a native program. JSON with a word as a value, such as `{m_Text:true}`, is refused: without its quotes there is no telling whether it was a string or a boolean.

Words left after the tool name that are not part of a `--name value` pair are not dropped; the call stops with exit code 2.

`call` returns once the work it started is over.

- `play_mode_play` and `play_mode_stop` ask `play_mode_status` until the change of mode has finished, domain reload included, and print that status. If the Editor did not enter play mode (compile errors, for example), the call prints `error [play_refused]` with the reason and exits 1.
- A call that returns a job id waits for the job and prints its result.
- When `asset_refresh` sets off a script compile, the call waits for the compile and the domain reload to end. If the scripts do not compile, it prints `error [compile_failed]` and exits 1.
- `--wait-timeout <seconds>` sets how long to wait: 60 seconds for play mode, 120 for a job and 300 for a compile by default. The work goes on in the Editor when the wait runs out, and the call exits 4.
- `--no-wait` prints the first answer and returns.

JSON is indented in a terminal and packed when the output is piped or redirected. `--compact` packs it in a terminal too.

`render_compare`, and `render_sheet` when `save_path` is set, run inside the CLI instead of being sent to the Editor. They only read and write image files, so they work while the Editor is compiling or closed, and the numbers and pixels are the same as over MCP. Relative paths are resolved against the project folder, so they still need an Editor with that project open. Images other than 8-bit RGB or RGBA PNGs, such as JPGs, also go to the Editor.

Pass C# snippets with `--file`. Passing a snippet through both a shell and a JSON encoder loses the backslashes in its string literals. The result is a compile error inside generated source that the caller never sees. `--file` sends the snippet base64-encoded and avoids both layers.

With `--bare`, `execute_code` prints only the value the snippet returned: a string without quotes or escapes, anything else as JSON. Whatever else the reply carries, such as log `output` or `unsavedScenes`, goes to stderr. A failed snippet prints nothing on stdout and exits 1.

```bash
count=$(isuzu-unity-cli call execute_code --bare --file count.cs)
```

In Bash, a pipeline exits with the code of its last command. Use `set -o pipefail`, or take the output into a variable as above, so that a failed call is not read as a success.

## Project selection

Inside a project, `--project` is unnecessary. That holds with several Editors open as well. When the working directory sits under exactly one project, the CLI selects that project.

```bash
cd "/work/UnityProjects/MyGame/Assets/Scripts"
isuzu-unity-cli call play_mode_status
# goes to the MyGame Editor, the project this directory belongs to
```

`isuzu-unity-cli projects` marks that project with `containsWorkingDirectory`.

Run from outside every project, the CLI selects the only running Editor. If several Editors are running, it lists the candidates and stops with exit code 3.

Run from inside a Unity project folder that no running Editor has open, it stops with exit code 3 as well, rather than defaulting to whichever Editor happens to be open. Open that project, or pass `--project` to choose another.

`--project` is matched in this order:

1. The product name (Player Settings > Product Name), exactly, ignoring case.
2. The folder name shown in the Editor's title bar, exactly, ignoring case.
3. A unique substring of either name. `mcp-stdio`, `setup --mcp` and `update --project` skip this step, because they bind a session to the project or modify its files.

Any value that contains a slash (`/` or `\`), or is exactly `.` or `..`, is treated as a path. A relative path is resolved against the working directory, and only the project at that exact path is selected; no name is tried. Paths are compared case-sensitively, except for a Windows drive letter.

After selection, `verify`, `jobs --wait` and `mcp-stdio` reconnect only to the same project path. They accept a new port, token or product name, but never switch to another project. When several descriptors name that path, each one is asked for `/health` with its own token, and the one that answers is used. When not exactly one answers, or no Editor has that path open, the command stops with the reason and how to switch. To use another project, run a new command, or restart the MCP server for `mcp-stdio`.

`mcp-stdio` can start before an Editor is open. It becomes bound when it first selects a project. Descriptors without an absolute project path can be used initially, but cannot be rediscovered safely after a connection failure.

A reconnect is refused even for the same project when its path is written differently:

- The project was reopened through a directory junction, a `subst` drive or an 8.3 short name.
- The project was reopened through a path with different casing, other than the drive letter.
- The project was moved or copied.

## Exit codes

| Code | Meaning |
|---|---|
| 0 | success |
| 1 | error (for `verify`: compile errors, failed tests, or inconclusive tests) |
| 2 | bad arguments. An option the command does not have, an option missing its value, and `call` without a tool name all return it. So does a `verify` `--timeout` that is not a positive number, or a `verify` `--logs` that is not a count |
| 3 | no Editor found, the choice is ambiguous, the selected project cannot be reconnected to, or the Editor kept rejecting the token |
| 4 | `verify`, `jobs --wait` or `wait` exceeded `--timeout`, or `call` exceeded `--wait-timeout`. Nothing is visibly wrong and the work goes on |
| 5 | When the wait ran out, the Editor was waiting for a dialog to be answered. stderr carries `error [awaiting_dialog]` with the title and buttons. Waiting again never ends; answer it with `editor_dialog_press` |
| 6 | When the wait ran out, the Editor was compiling, importing, or inside another call. stderr carries `error [editor_busy]`. Waiting again gets there |
| 130 | interrupted with Ctrl+C |

Errors go to stderr. That makes the CLI usable in scripts.

Up to 4.4.2 a wait that ran out exited 4 whatever the reason. A script that checks for 4 alone should treat 5 and 6 as a timeout too. The difference between 5 and 6 is read from the Editor's `/health`. Dialog detection works on Windows only, so elsewhere an Editor stopped on a dialog exits 6 or 4.

## verify

`verify` collects the steps that follow a script edit into a single call. It requests a recompile and waits for the domain reload to finish. It then collects the errors, runs the tests and summarises the result.

```bash
isuzu-unity-cli verify                       # recompile, collect errors, read console errors
isuzu-unity-cli verify --test                # also run the EditMode suite and list failures
isuzu-unity-cli verify --test --filter Foo   # narrow the tests (also --assembly / --category)
isuzu-unity-cli verify --no-compile --test   # skip the compile, tests only
isuzu-unity-cli verify --raw                 # the summary as JSON
isuzu-unity-cli verify --test --raw > before.json     # save what fails now
isuzu-unity-cli verify --test --baseline before.json  # only new failures decide the result
```

The Editor's server goes down during the compile. `verify` expects the connection errors in that window and waits. It re-reads the descriptor before continuing. `--timeout` defaults to 300 seconds.

The first five compile errors are printed with their line and one line of source either side.

With `--test`, a completed run containing failed or inconclusive tests exits 1. A run that matched no test prints `tests: none matched` and exits 1, so a mistyped filter is not taken for a pass. Skipped tests alone do not fail verification. The counts cover the whole run, even when the Editor limits the returned details. In `--raw` output, `tests.ranAny` says whether any test ran, `tests.inconclusive` reports the inconclusive count and `tests.truncated` indicates that the details are incomplete; `tests.failures` contains only the non-success details returned by the Editor, excluding skipped tests.

`--baseline <file>` takes what an earlier `verify --test --raw` printed, and the tests that failed in it no longer decide the result. Only new failures are listed; the known ones are given as a count. Tests that failed then and are not among the failures now are named too: as `fixed` when they passed, and as `did NOT run now` when a filter left them out or they were skipped. The latter may still be broken, and do not change the exit code. Tests are matched by full name. The Editor names at most 200 failures, and a run with more than that exits 1. With `--raw`, `tests.baseline` holds `new`, `known`, `fixed`, `notRun` and `unnamed`.

When the token is rejected, the descriptor is read again as well. If the token there has not changed, it keeps reading for 15 seconds, then stops with exit code 3. With `--raw`, a summary of the steps that ran is still printed, with `ok: false`.

Console errors are counted. They do not decide the result, because old entries can linger.

## jobs

Work slower than `syncWaitMs` (3 seconds by default) returns a job id instead of a result.

```json
{"state":"running","jobId":"execute_code-3","poll":"/jobs/execute_code-3"}
```

`isuzu-unity-cli jobs` lists jobs. `isuzu-unity-cli jobs <id>` reports one job's state and result.

`call` waits for a job by default. When a job id comes back anyway, because of `--no-wait` or because the wait ran out, do not repeat the call. The work is still running, and repeating the call runs it twice.

`--wait` polls until the job ends and prints only its last answer. Whatever is holding the Editor up while the wait lasts — a compilation, a dialog, a main thread that has not come back — is reported on stderr. Exit codes: 0 the job completed, 1 it failed or was cancelled, 2 an option is wrong, 3 no Editor or an ambiguous one, 4 the wait timed out.

`--timeout <seconds>` (300 by default) gives up waiting. The job itself keeps running in the Editor.

## open

`open` opens a project in Unity and returns once the Editor is ready to accept calls. Without a folder it opens the project that contains the working directory.

```bash
isuzu-unity-cli open "/work/UnityProjects/MyGame"
```

It starts only the version named in `ProjectSettings/ProjectVersion.txt`. Opening a project in another version converts it, so when that version is not installed the command lists the ones that are and stops. Unity is looked for in the Hub's default install folder, the folder chosen in the Hub, and the Editors added to the Hub by hand.

An Editor that already has the project open is waited for, not started again. A project without the package is not started, because its Editor would never answer.

When Unity did not close properly, it leaves backups of unsaved scenes in `Temp/__Backupscenes`. The next start then stops at a dialog that asks whether to keep them, before the server is up, and a headless start deletes them without asking. `open` moves them to `Logs/SceneBackups/<time>` first and prints where. To open one, copy it into `Assets` with the extension `.unity`.

`--timeout` defaults to 600 seconds. Unity stays open when it runs out. The exit codes are those of `wait`, plus 1 when Unity closed before it was ready and 3 when the version is not installed.

Unity's own launch arguments go after `--` and are passed through as they are.

```bash
isuzu-unity-cli open "/work/UnityProjects/MyGame" -- -desiredWorkerCount 2
```

`-projectPath`, `-createProject`, `-batchmode` and `-quit` are refused because they conflict with what `open` does, and so is `-logFile` with `--headless`. The arguments have no effect if the Editor is already open.

### Headless

`--headless` opens the project without a window, for automation that needs no screen and for checks behind other work.

```bash
isuzu-unity-cli open "/work/UnityProjects/MyGame" --headless
isuzu-unity-cli close "/work/UnityProjects/MyGame"
```

Without windows there is no Scene view or Editor panel to capture. The game view renders, and `position` and `look_at` move its viewpoint. Dialogs are not shown, and Unity goes on with the default answer. Play mode runs at about 60 frames a second.

By default Unity has no render thread without a window and renders on the main thread. To measure times like those of an open Editor, start it with `-force-gfx-mt`, or with `-force-gfx-jobs split` or `-force-gfx-jobs native` if the project uses graphics jobs.

```bash
isuzu-unity-cli open "/work/UnityProjects/MyGame" --headless -- -force-gfx-mt -releaseCodeOptimization
```

- Unity does not start headless while scripts do not compile. `open` prints the errors and exits 1.
- The log is `Logs/isuzu-unity-cli-headless.log` in the project.
- The package has to be 4.6.0 or later. An older one would never answer, so `open` stops before starting Unity.
- The Editor runs until it is closed. Use `close` when you are done.

## close

`close` closes the Unity that has a project open and returns once the process has gone. It works with and without a window.

It refuses, and says why, when a scene, prefab or window has unsaved changes, in play mode, and during a test run. `--discard` closes anyway and loses them. Unity saves modified assets on the way out.

It closes only the project given as a folder, with `--project`, or around the working directory. The only Editor running is not closed unless one of these means it.

`--timeout` defaults to 120 seconds, and Unity is not killed when it runs out. Exit codes: 0 closed, 1 refused, 2 an option is wrong or no project was named, 3 no Editor has the project open, 4 not gone in time. With 5, a dialog is waiting for an answer, and 6, compiling, importing or inside another call, the request to close was not sent.

## wait

`wait` returns once the Editor would answer a call. It goes between starting Unity, or changing a script, and the next call.

```bash
isuzu-unity-cli wait                 # up to 300 seconds by default
isuzu-unity-cli wait --timeout 600   # a project whose first import is long
```

It waits out four things: an Editor that is not open yet, a server that is down for a domain reload, a compilation or an import, and a main thread held by a dialog or anything else. When the Editor is ready it prints `{"ready":true,"project":...,"unity":...,"waitedSec":...}` and exits 0. `--raw` prints the `/health` report instead.

A dialog is named on stderr, with its title and buttons, as soon as it is seen, so it can be answered before the time is up. Once it is answered the wait carries on and ends with 0.

Exit codes: 0 ready, 2 an option is wrong, 3 no Editor appeared, 4 not ready in time, 5 a dialog is waiting for an answer, 6 compiling, importing or inside another call. Several running Editors with nothing to choose between them stops with 3 at once, because waiting does not resolve it.

## gpu

`gpu` shows, for each graphics card, its load, its dedicated and shared memory and the processes using it, and how much commit the machine has left. It needs no Editor. Windows only.

```bash
isuzu-unity-cli gpu                              # as it is now
isuzu-unity-cli gpu --wait                       # until the load is below 20%
isuzu-unity-cli gpu --wait --free-memory 4000    # and 4,000 MB of dedicated memory are free
isuzu-unity-cli gpu --wait --free-commit 60000   # and the machine can commit 60,000 MB more
```

Put `--wait` before a measurement or a capture to let a game or another measurement finish. It checks once a second and exits 0 after 5 checks in a row meet the conditions.

- `--below <percent>`: a load under this counts as free. Defaults to 20.
- `--free-memory <MB>`: also require this much free dedicated memory.
- `--free-commit <MB>`: also require this much free commit on the machine. Before opening another large project, give what its Editor uses plus a margin. What Editors already running will still take is not counted.
- `--adapter <name>`: only the cards whose name contains this. Without it, every card has to be free.
- `--timeout <seconds>`: how long to wait. Defaults to 300.

The load is that of the busiest engine, as in Task Manager. `processes` lists up to 8 processes with a load of 1% or more, or 100 MB of dedicated memory or more, busiest first.

Exit codes: 0 shown or free, 1 the counters cannot be read, 2 an option is wrong, 4 not free in time. With 4, stderr says what was still in use.

## profile-diff

`profile-diff` compares two measurements and lists the largest changes first. It needs no Editor.

```bash
isuzu-unity-cli profile-diff Logs/before.json Logs/after.json
isuzu-unity-cli profile-diff Logs/before.json Logs/after.json --by total --top 50
isuzu-unity-cli profile-diff before-1.json after-1.json --before before-2.json --after after-2.json
```

The files are what [`McpSnippet.Measure`](async-snippets.md) saved. Times taken by a script of your own work too, as `{"name": [ms of lap 1, lap 2, lap 3]}`.

- `deltaMs`: the difference between the medians over the laps. Negative is faster after.
- `noiseMs`: how far apart the laps of one file are, slowest minus fastest. The larger of the two files.
- `withinNoise`: true when the change is no larger than `noiseMs`, so it cannot be put down to the change.
- `frameMsWithoutFileClosing`: frame times without the time the Editor spent closing files, when both sides have them.
- `mainThread`: how [what the main thread spent a frame on](async-snippets.md) changed. It tells why a cheaper GPU marker did not shorten the frame.
- `host`: [what the computer was like](async-snippets.md) during both. `notes` says so when a fixed calculation took over 10% more or less time, or other programs used over one core more or less, or when over 99% of the GPU memory was in use during a lap.
- `loggedErrors`: if a side logged errors or exceptions while it was measured, `notes` gives their number and message, because work that an exception cut short looks faster.
- Package versions: `notes` lists the packages that differ. When versions are switched within one project, machine code of the other version left in `Library/BurstCache` can be used. Delete `BurstCache` when switching, before measuring.
- `calls`: calls per frame, and how they changed.

Starting Unity again changes times even when nothing else did, and the laps of a single start leave that out of `noiseMs`. When before and after are measured in different starts, measure each in two starts or more and pass the further files with `--before` and `--after`, as often as needed. The laps of all files of one side are compared as one measurement. `notes` says so when one side has a single start.

`--by total` compares the time including what a marker calls; the default, `self`, leaves that out. `--top` is how many markers to show, 20 by default. `notes` says so when code optimization or the number of frames differs between the files.

Exit codes: 0 compared, 2 a file or an option is wrong.

## test-results

`test-results` reads the XML that Unity's `-runTests` wrote to `-testResults`, and shows the tests that failed and why. It needs no Editor. To run tests in an open Editor, use `verify --test`.

```bash
isuzu-unity-cli test-results Logs/tests.xml
isuzu-unity-cli test-results "Logs/tests_*.xml" --baseline Logs/before.xml
isuzu-unity-cli test-results Logs/tests.xml --filter 'Shadow.*Moving'
```

After the counts of each file come the failed tests with their message, the top of the stack trace and what the test printed. Cases that differ only in their arguments and failed with the same message are shown once, with their number. With more than 10 different failures, each takes one line. Skipped tests are counted by reason. Inconclusive tests are shown apart from failures, but count as failures for the exit code, as they do for `verify`.

- `--filter <regex>`: only the tests whose full name matches, those that passed among them.
- `--baseline <file>`: compare with an earlier result, and tell new failures from those that failed before, those `fixed` and those that `did NOT run now`. Those that failed before take one line each, with the reason when there are 10 or fewer. New failures are divided into tests that passed before and tests the earlier result does not have. A failure that took a second or more shows its time before and now. Can be repeated.
- `--known <file>`: leave out failures whose reason is known. The file has one regular expression a line, and the reason after a `#`. Entries that passed are reported, so they can be removed.
- `--expect <regex>`: exit 1 unless at least one matching test passed or failed. Can be repeated.
- `--raw`: print JSON, with messages and stack traces in full.

Exit codes: 0 nothing failed, 1 a test failed or a file has no tests, 2 a file or an option is wrong. Failures that `--baseline` already has or `--known` lists do not count. With `--filter`, 1 also means that no file has a matching test.

## tools

`isuzu-unity-cli tools` prints only the tool names, one line per group. A listing with every description is more than an agent's shell tool shows in one reply, and it arrives cut off.

- `tools <tool> [<tool>...]` prints the named tools' descriptions and, for each argument, its name, type, default, whether it is required, and what it means.
- `tools --search <words>` prints up to ten tools whose name, description or argument names contain the words, name matches first.
- `tools --long` prints every tool with its arguments and description.
- `--raw` prints the catalog as the Editor returns it; with a tool name, only that tool's definition.
- `--group <name>[,<name>]` filters by group. The groups are `diagnostics`, `authoring`, `rendering`, `timeline`, `build`, `code` and `input`.

## setup

```bash
isuzu-unity-cli setup                                            # install the agent skill for Claude Code and Codex
isuzu-unity-cli setup --mcp --agent claude-code --scope project  # also register the MCP endpoint
isuzu-unity-cli setup --agent codex --group code                 # register the MCP endpoint with the code group only
```

`--mcp` needs a running Editor. The URL and the token come from that Editor's descriptor. `--group` adds `?group=` to the registered URL, so the client is offered only that group's tools (a client registered through the stdio bridge gets a `--group` argument instead). `--group` on its own registers the MCP endpoint too. `doctor --fix` keeps the groups when it rewrites an entry. The flags are described in [Connecting MCP clients](mcp-clients.md). A leftover v3 skill folder is removed.

`--project` is matched only by exact name or by path. When nothing matches, the reason is printed.

## update

The CLI and the Unity package are released under one version, and the release refuses to publish them apart. On a machine they drift anyway: `upgrade` replaces the CLI and the package is updated somewhere else entirely.

```bash
isuzu-unity-cli update --dry-run   # what would change
isuzu-unity-cli update             # the CLI, then every running Editor's package
isuzu-unity-cli update --project X # only that project's package
isuzu-unity-cli update --release v4.3.1 # the CLI and every package to that version, an older one too
```

Four of the six ways the package can be installed cannot be updated from here, and each is named with the step that does move it:

| How it is installed | What `update` does |
|---|---|
| A git URL in `Packages/manifest.json` | Rewrites the tag in the dependency |
| A version from a registry | Rewrites the version |
| `file:` — a working copy | Refuses. Pulling it forward is git's job |
| A folder under `Packages/` | Refuses. Unity loads that and ignores the manifest, so editing the manifest would change a line nothing reads |
| VCC or ALCOM | Refuses. Those keep their own record in `vpm-manifest.json`; update it there |

After a rewrite, Unity resolves the manifest when the Editor next has focus. `package_resolve` does it without waiting.

If the CLI was installed with winget or as a dotnet tool, `update` and `upgrade` do not replace it. They print that tool's update command instead, and refuse `--release`. Until the CLI has been updated that way, each project's package is moved only as far as the version the CLI runs, and a project already on a newer version is left unchanged.

Every other command says once, on stderr, when a newer release exists. That line is read from what `doctor` or `update` last found out and never from the network: a whole `call` finishes in about 20 ms, and asking GitHub carries a five-second timeout.

## doctor / upgrade / uninstall

```bash
isuzu-unity-cli doctor          # what is installed, where, and what is stale
isuzu-unity-cli doctor --fix    # repairs what it finds, e.g. a stale skill or an entry whose port moved
isuzu-unity-cli upgrade         # updates the CLI alone; --release pins one
isuzu-unity-cli uninstall       # lists what would go
isuzu-unity-cli uninstall --yes # removes it
```

`doctor --fix` rewrites an entry whose token ties it to a running Editor, and a Claude Code entry filed under that Editor's project path. An entry that points at the same URL with a different token is left alone, since there is no reliable way to tell which project it belongs to, and `setup --mcp` is suggested instead.

`uninstall` removes only the `isuzu-unity` entry from your MCP client configs. It touches no other server and no other setting.

It refuses to run while an Editor is running, because that Editor would republish its descriptor right after. The refusal names the Editors that are still open and asks you to close them first. The Unity package itself is removed through the Package Manager.

## Where the time goes

Set `UNITY_MCP_TRACE=1` and the CLI prints the elapsed time at each stage on stderr. Each time is measured from the process start.

```
trace runtime-start      14.6 ms
trace main               16.1 ms
trace parsed             16.3 ms
trace resolved           16.7 ms
trace request-built      16.9 ms
trace connected          18.4 ms
trace response           20.2 ms
trace reported           20.4 ms
```

`runtime-start` is the time from the process start the OS recorded until `Main` runs. That is the executable's own start-up.

Everything up to `resolved` is reading the descriptor. `connected` to `response` is the Editor's side. That span grows on an unfocused Editor. See the `loopWaker` entry in [Troubleshooting](troubleshooting.md).

## WSL2 agent, Windows Editor

The Editor binds only to the Windows-side `127.0.0.1`, and it writes its descriptors under the Windows profile. A CLI inside WSL2 therefore sees neither by default.

Point `UNITY_MCP_STATE_DIR=/mnt/c/Users/<you>/AppData/Local/UnityMCP` at the descriptors. Set `UNITY_MCP_HOST` to the Windows host address.

On the Windows side, forward the port with `netsh interface portproxy` or enable WSL2 mirrored networking. Beyond these workarounds, this setup is not supported.

## What this puts on your machine

All state lives under a single root.

| Path | Contents |
|---|---|
| `%LOCALAPPDATA%\UnityMCP\instances\` | Descriptors for running Editors, carrying the port, the MCP URL and where to find the token. A descriptor is removed when its Editor quits. On start, descriptors whose process has exited are removed as well |
| `%LOCALAPPDATA%\UnityMCP\tokens\` | The bearer token for each project |
| `%LOCALAPPDATA%\UnityMCP\cache\` | Cached tool catalog |
| `%LOCALAPPDATA%\UnityMCP\tools\` | JSON files for [defined tools](defined-tools.md) |
| `%LOCALAPPDATA%\UnityMCP\recordings\` | Recordings made by the [input tools](input-tools.md) |
| The CLI binary | `dotnet tool install` puts it in the global tool location. The install script puts it in the per-user executable location |
| `~/.claude/skills/isuzu-unity-cli/` | The Claude Code skill, installed by `setup`. It goes under `CLAUDE_CONFIG_DIR` when that is set |
| `~/.codex/skills/isuzu-unity-cli/` | The Codex skill, installed by `setup`. It goes under `CODEX_HOME` when that is set |
| The `isuzu-unity` entry in your MCP client config | Added by `setup --mcp` |

On macOS and Linux the root is under `~/.local/share` or `~/Library/Application Support` instead. `isuzu-unity-cli doctor` prints the real locations.
