# Changelog

## [Unreleased]

## [4.6.0] - 2026-12-29

### Added
- `asset_refresh` imports whatever changed on disk, without a path. When a script changed, the CLI waits for the compile and the domain reload to finish, and exits 1 with `error [compile_failed]` if it does not compile.
- `call execute_code --bare` prints only the snippet's return value: a string without quotes or escapes, anything else as JSON. Log output and the other fields of the reply go to stderr, and a failed snippet leaves stdout empty.
- `capture_screenshot` takes `position`, `look_at`, `rotation` and `fov` to render the game or scene view from another viewpoint. The camera is restored after every render, including each of the `warmup_frames`, so a cancelled call or a domain reload cannot leave it moved.
- `isuzu-unity-cli open [folder]` opens a project in the Unity version it was saved with and returns once the Editor is ready to accept calls. It never falls back to another version, waits for an Editor that already has the project open instead of starting a second one, and ends at once if Unity closes before it is ready. Scenes that Unity backed up before a crash are moved to `Logs/SceneBackups`, because the next start would stop at a dialog about them, or delete them when headless.
- `isuzu-unity-cli open --headless` opens a project without a window and supports every tool that does not need one: compilation, tests, Play mode, C#, and Game view captures. It uses almost no CPU while idle. If scripts fail to compile, Unity does not start headless and the command prints the errors.
- `isuzu-unity-cli open <folder> -- <arguments>` passes Unity's own launch arguments, such as `-desiredWorkerCount 2`, to the Editor it starts.
- `isuzu-unity-cli close [folder]` closes the Unity Editor that has a project open and returns once the process has exited. It refuses to close when there are unsaved changes unless `--discard` is passed, never force-kills the process, and never targets an Editor simply because it is the only one running. The tool behind it is `editor_quit`.
- `isuzu-unity-cli gpu` shows the load, the memory and the processes of each graphics card, and `gpu --wait` returns once they are free. It needs no Editor, so it can go before a measurement or a capture. `--free-commit <MB>` also waits until the machine has memory for another Editor. Windows only.
- `McpSnippet.Measure` in `execute_code` measures the same frames over several laps, moving a camera along a path if asked, and saves the time and calls of every marker in each lap. `beginLap` puts the scene back at the start of each lap, and `warmupLaps` runs laps first that are not measured. `frameMsWithoutFileClosing` leaves out the time the Editor spends closing files, which a player does not. `mainThread` splits each frame into work of the main thread and waits for the render thread, jobs and the GPU, and `waits` names the longest waits. `worstFrames` tells which frame of each lap took longest and why. `host` records how fast the computer ran and how many cores other programs used and how full the GPU memory was, and `profile-diff` notes a difference. `loggedErrors` counts the errors and exceptions of each lap, which `profile-diff` notes too, because work cut short by an exception looks faster. The versions of all packages are saved, and `profile-diff` names those that differ. Editor code outside `execute_code`, such as a method started with `-executeMethod`, can call it too.
- `McpSnippet.Allocations` in `execute_code` ranks the methods that allocate managed memory over a window of frames, by count and by bytes, with their callers. It also gives the garbage collections in that window, with their time, thread and enclosing markers.
- `isuzu-unity-cli profile-diff <before> <after>` compares two such measurements, largest change first, and marks the changes that are within the spread between laps. It also takes times measured by other tools, and `--before` and `--after` add files from further starts of Unity to a side.
- `execute_code` snippets have `System.IO` imported, so `File` and `Path` no longer need the full name.
- `render_sheet` puts several images side by side on one sheet and can crop the same region from each, so captures can be compared by eye without Python or any other tool outside Unity.
- `isuzu-unity-cli verify --test --baseline <file>` fails only on tests that did not already fail in an earlier run. The file is what `verify --test --raw` printed for that run. Earlier failures are told apart into those that passed now and those that did not run.
- `isuzu-unity-cli test-results <file>...` shows what failed and why in the XML files Unity's own `-runTests` wrote, without an Editor. `--baseline` tells new failures from earlier ones, `--known` leaves out those listed with a reason, and `--expect` fails when a test that should have run did not.
- `render_profile_frame` takes `top` and ranks the markers that cost most, without knowing their names: the main thread by self and by total time, the other threads by self time, and the GPU. Each carries its calls per frame.

### Changed
- `execute_code` calls private and internal types and members directly, on Mono and on CoreCLR. A snippet that names one is compiled a second time with every member visible, so internal API such as `UnityEditor.VFX` needs neither reflection nor an assembly in the project. This replaces the hint that spelled out the reflection call.
- The agent skill has a Bash template beside the PowerShell one. It stops at the first failed call, including one whose output goes through a pipe, which Bash otherwise reads as a success.
- The agent skill checks a recorded movie with Unity's own `VideoPlayer` instead of ffmpeg, and tells the agent not to reach for Python or jq. Nothing outside the CLI and the package has to be installed.
- `render_compare`, `render_sheet` and depth captures read the pixels in place instead of copying each image. Comparing two 4K images allocates about 63 MB less and takes 95 ms instead of 262 ms, or 186 ms instead of 1,169 ms when every pixel differs. The reported values are unchanged.
- The server no longer allocates on every Editor update while it is idle.
- The CLI now handles `render_compare`, and `render_sheet` when `save_path` is set, itself instead of sending them to the Editor. They no longer block the main thread and work while the Editor is compiling or closed. Comparing two 4K images from the CLI takes 17 ms instead of 103 ms, and a sheet of six takes 47 ms instead of 544 ms. The numbers and pixels are the same as over MCP. Relative paths still need an open Editor, and images other than 8-bit RGB or RGBA PNGs still go to it.
- `open` on a project without the package now shows the line to add to its `Packages/manifest.json`, and a headless Editor that closed because its packages did not resolve is reported with Unity's reasons.
- A log line that repeats in a row appears once in the `output` of `execute_code`, followed by its count, such as `(x11)`.
- `render_profile_frame` reports `codeOptimization`, and warns when it is `debug`: the Editor then runs C# unoptimized, and script times read higher than in Release.
- `render_profile_frame` and `McpSnippet.Measure` report `renderingThreading`, and warn when an Editor without a window renders on the main thread. Its main thread times then include what the render thread does in an open Editor.
- GPU times in `render_profile_frame` are right in an Editor without a window. Unity could read them before the GPU had finished, which left zeros or impossible times, so both `render_profile_frame` and `McpSnippet.Measure` now wait for the frame before last in such an Editor. A GPU time is also no longer halved when the Editor closes two GPU frames for one frame of the game.
- `top` in `render_profile_frame` and `McpSnippet.Measure` no longer time single draws and dispatches on the GPU. In a scene with thousands of draws they used up the timestamps Unity has, and the GPU times of the passes were lost or credited to another marker.
- `test_results` lists failures before skipped tests when it reaches its limit, so skipped tests cannot push a failure out of the reply. `verify --raw` adds the `fullName` of each failure.
- `--help` after a command shows only that command, and `call <tool> --help` shows the arguments of the tool. Both printed the whole help.
- `call` names `--wait-timeout` when a tool refuses `--timeout`, and when the wait for a job runs out.
- A main thread that is busy for more than 5 seconds is reported as inside a tool call when it is, and as `call` in `blockedBy`. Every such stop used to read as a possible dialog.
- The x64 binaries of the CLI need a processor with SSE4.2: Intel from about 2009, AMD from about 2011 to 2013 depending on the line.
- `call` no longer reports a stalled main thread or a progress window while it waits for a job. If the wait runs out, it still says what held the Editor.
- `health` answers `state` as `starting` until the Editor's main thread has run once, `busy` while a dialog, a progress window or a call holds it, and `running` otherwise. It said `running` from the moment the server listened, which is before the project has finished opening.
- `test_results` carries a `message` when a run ended without running any test, naming the filter that matched nothing. `verify` names it too, and still exits 1.
- The agent skill gives the snippet that waits for shaders to compile.
- The agent skill says to run `u verify` after editing a C# file. An Editor that is not focused does not compile on its own, and agents ended bug fixes with the old code still running.

### Fixed
- Installed from Git beside `com.unity.memoryprofiler`, the package shared an asset GUID with it. Unity ignored one of the package's scripts and resolved others to the wrong classes, so the saved preferences were not read and every domain reload logged `is missing the class attribute 'ExtensionOfNativeClass'`. The six GUIDs of that kind are now random.
- `render_sheet` read every image before it refused a sheet that was too tall.
- `call <tool> -- <arguments>` dropped everything after `--`. It is refused now.
- On Windows, `--project <path>` and the working directory did not match an Editor opened through an 8.3 short path such as `C:/Users/LONGNA~1/...`, which is what `%TEMP%` holds for a long user name. `wait` then ran until its timeout with the Editor open.
- `call` reported only the first thing that held the Editor while it waited, so a dialog that opened after a stall was not mentioned until the wait ran out. A dialog that needs an answer is now reported as soon as it appears.
- `verify` printed a progress window again each time the seconds in its title changed ("busy for 10s"). It is printed once.
- A client that closed its connection before the reply was written left `[McpHttpServer] Request error` in the Console, and `verify` counted it as an error of the project.

## [4.5.0] - 2026-12-21

### Added
- `update` and `doctor` find an installed Claude Desktop extension and, when it is older, name the release's `isuzu-unity-cli.mcpb` to replace it with. Nothing else updates the CLI inside the extension.
- `execute_code` supports top-level await, `await foreach`, `await using`, and per-execution `McpSnippet.Token`, `NextFrame()`, `Frames(n)` and `Until(condition, timeoutSeconds)` helpers. Frame waits count Editor updates; they do not guarantee rendering convergence.
- `execute_code` takes `args`, read inside the snippet as `args["name"]`, so a snippet run again with other values stays the same text and is compiled once. The CLI passes them as `--args.<name> <value>`, and `call execute_code --file -` reads the snippet from standard input.
- A compile error in a snippet carries a hint where the compiler knows more than its message: the signatures of members with a close name, the one type a missing name can mean, the text of an `[Obsolete]` attribute, and, for a private or internal member, the reflection call that reaches it. Snippets are compiled against public metadata, so such a member reads as missing rather than inaccessible.
- `setup` takes `--group <g>[,<g>]` and registers the MCP server with `?group=` in its URL, or `--group` for a client on the stdio bridge. `doctor --fix` keeps the groups when it rewrites an entry. Codex loads every tool definition it is offered at the start of a session and carries them in every later request, so the README now recommends the skill alone for Claude Code and Codex.
- `capture_screenshot` takes `warmup_frames`: it renders the camera once a frame for that many Editor frames before the capture. In edit mode nothing renders a camera unless a view repaints, so temporal anti-aliasing and auto exposure stayed where they were however long the caller waited, and agents took dozens of throwaway captures to converge them. `Time.frameCount` does not advance in edit mode, so an effect keyed on the frame number still converges only in play mode.
- `capture_screenshot` and `render_capture_ab` take `render_at`. `view` renders at the size of the view the camera normally draws into and scales only the picture. A capture at a size of another shape is another frustum, and in one pipeline repeated captures at such a size differed from each other by 15-24% of their pixels against 1-1.5% at the view's shape.
- `render_capture_ab` takes `change_code` and `restore_code` in place of `hide`, so the change it measures can be a material property, a light or a setting rather than only hiding objects. Both are compiled before the first capture, and `restore_code` runs after the last one, when the call is cancelled and when the domain reloads.
- `render_profile_frame` reports each named marker's GPU time under `<name> (gpu)` beside its CPU time. The CPU time of a render pass only covers recording its commands. A marker that carried no GPU time is named in `silentGpu` rather than reported as zero.
- `isuzu-unity-cli wait` returns once the Editor would answer a call: it is open, its server is back from a domain reload, it is not compiling or importing, and nothing holds its main thread. The step between starting Unity or changing a script and the next call was a guessed sleep or a loop over a call that fails until it does not, and neither notices a dialog. An Editor that is not open yet is waited for; several to choose from stops at once.
- MCP tools `job_wait` and `job_cancel`. `job_wait` answers when the job ends, or after `timeout_seconds` (25 by default, 50 at most) with what holds the Editor, so a client without a shell no longer polls `job_status`. `job_cancel` stops a job that has not started and says so when it already has.
- The MCP URL takes `exclude=<tool>[,<tool>]`, where `*` stands for any run of characters, and `readonly=1`, which leaves the tools published with `readOnlyHint`. Both take the tools out of `tools/list` and refuse them on `tools/call` with `tool_disabled`. `mcp-stdio` passes them as `--exclude` and `--read-only`. They keep a tool out of a model's hands and are not a security boundary: the same token still calls every tool over `/tools/<name>`.
- `/health` reports `mainThread.blockedBy`: `dialog`, `call`, `progress`, `stalled` or null.
- `play_mode_step` takes `until`, C# that returns a bool, evaluated before stepping and after every frame; stepping stops at the first true with `stopReason: until`. With `changes`, one call reproduces a state and returns how the watched values got there.

### Changed
- MCP and REST job cancellation report `cancelled_before_start`, `cancel_requested`, `already_started` or `already_finished`. Async snippets can catch cancellation and continue. Domain reload and server shutdown fail pending snippets with `execution_interrupted`; the CLI never replays those calls and ends a job wait when its server connection is lost.
- On Windows with winget, the Settings window's Install button runs `winget install --id IsuzuShiranui.IsuzuUnityCli`, and Copy command copies it, so the CLI is updated and removed with winget. The install script is still named below it for a machine where winget does not work. A failed winget is not followed by the script, since winget also fails when the CLI is already installed or its agreement was declined.
- `render_capture_ab` renders the camera once in each settle frame, so the noise and the change are measured across frames the pipeline actually rendered, and `settle_frames` goes up to 300.
- A new `execute_code` snippet compiles in about 37 ms instead of 510 ms, measured against 4.4.2 on Unity 6000.5: a metadata reference is made once for each assembly and reused while the loaded assemblies stay the same, rather than rebuilt on every compile.
- `execute_code` replies leave out empty fields of the envelope (`output`, `note` and the like); the return value is never trimmed. A compile error reports one error per line and three in all, followed by how many more there are.
- `call execute_code --file -` reads standard input as UTF-8. It was read with the console code page, which garbled a non-ASCII snippet piped from a bash heredoc on a Japanese Windows.
- `console_read_logs` reads the severities in `type` whatever their case, so `Error`, as the Console and `LogType` spell it, is no longer refused.
- A wait that runs out says why in its exit code. `call`, `jobs --wait`, `verify` and `wait` exit 5 with `error [awaiting_dialog]` when a dialog is waiting for an answer and 6 with `error [editor_busy]` when the Editor is compiling, importing or inside another call; 4 is left for a wait with nothing visibly wrong. All three used to be 4, so a caller branching on the code could not tell slow work from an Editor that would not move until someone pressed a button. A script that checks for 4 alone should take 5 and 6 as a timeout too. `verify --raw` carries the same as `blockedBy`. The dialog is read from `/health`, so the codes also work against an older package.
- A call that becomes a job over MCP, and the MCP instructions, name `job_wait` as the way to hear when it ends.
- A group filter on the MCP URL keeps `job_wait` and `job_cancel` in the list beside `job_status`.

### Fixed
- The Claude Desktop extension `isuzu-unity-cli.mcpb` could not be installed: Claude Desktop refused it at preview with "Invalid comment length". `mcpb sign` appended the self-signature after the zip's end record without counting it in the record. The bundle is now unsigned, which Claude Desktop installs, and the release checks that nothing follows the end record.
- A snippet that changed an object with `Undo.RecordObject` and then saved its scene left the scene unsaved. Unity writes a recorded change a few Editor updates after the snippet returns, and writing it marks the scene dirty again, after the snippet had read `isDirty` as false. Recorded changes are now written before a scene the snippet saves.
- A change recorded after the snippet saved its scene left the scene looking saved. It is now marked dirty, and the reply names the scene in `unsavedScenes`.
- `editor_dialog_press` could report a dialog pressed while it stayed open. The press now goes to the dialog as the notification its button sends, which does not need the dialog to be the active window, and the tool waits for the dialog to close; when it does not, the call fails with `dialog_still_open`.
- `update` rewrites an agent skill left from an older CLI when winget or dotnet tool replaced the CLI. Only an update that installed the CLI itself did so before.
- `System.Reflection` is imported in a snippet, so the reflection call a compile error suggests for a private member compiles as written.

## [4.4.2] - 2026-09-17

### Changed
- `shader_errors` returned every message's full compile context, which is mostly the platform defines and disabled keywords of the variant it came from and made up about 70% of the reply. A message now carries `pass`, such as `Subshader 0 / ForwardLit / fragment`, and `include_details` brings the full context back.
- A call that turns into a job names `isuzu-unity-cli jobs <id> --wait` as the way to hear when it ends, and so do the MCP instructions. Told only to call `job_status`, agents wrote polling loops against the endpoint, which refuses a request without its token, and waited for an answer that never came.
- The bundled skill says how to wait for a job, a compile, an import and Package Manager, and why a hand-written wait loop never sees the end.
- `capture_screenshot` waits while a shader variant is compiling, and takes the picture again when rendering it started a compile. A variant still compiling draws as a cyan placeholder, so a capture taken meanwhile showed placeholders where the shaders should be. A wait that runs past ten minutes answers with the picture it has and `shadersStillCompiling`.

### Fixed
- An Editor that closed while answering a call, or whose server was stopped, came back as `non_json` with the advice to wait out a domain reload. When the Editor no longer publishes itself, the error is `editor_exited`.

## [4.4.1] - 2026-09-15

### Fixed
- `execute_code` crashed the Editor when its return value contained a Unity value such as a `Color` or a `Vector3`. Json.NET followed properties like `linear` and `normalized`, which return new values of the same type, until the stack overflowed. Unity values are now written as their components and Unity objects as their name and type, and a value nested more than 32 levels deep is returned as text.
- When a call's connection dropped, the CLI reported a domain reload that would end within seconds even if the Editor had closed, which led the caller to send the call that closed it again. The CLI now checks whether the Editor's process has ended, and if it has, the error is `editor_exited` and says the call may be what closed the Editor and that the project has to be opened again.

## [4.4.0] - 2026-09-14

### Added
- `ui_click` presses a uGUI element in play mode through the EventSystem, so it reaches a button while the Editor has no focus, which `input_pointer` does not. It finds the element by path, instance id, label or screen point, refuses when something else is in front of it, and reports the texts that changed.
- `play_mode_play` takes `paused`. `play_mode_step` takes `seconds` and `changes`: it steps until that much game time has passed and returns every value each path changed to, with its frame and time, so watching a value over time is one call rather than a step and a read per frame. `stopReason` says what ended the step.
- `play_mode_status` reports `pending` and `refused`, kept across the domain reload, so a caller can tell play mode that is still starting from a start the Editor refused.
- `inspect_read`, `inspect_list` and `inspect_write` take `asset_path`. A write to a prefab saves it and names the scene instances whose override kept their own value. `inspect_list` takes `property_path` to describe one property.
- `gameobject_add_component` takes `values`, written in the same undo step as the add.
- Snippets for `execute_code` can call `McpSnippet.PathOf`, `Find`, `IdOf` and `All<T>`.
- `tools --search <words>` finds a tool by what it does, and `tools <name>...` prints each argument's type, default and meaning. A name that is not a tool lists the names close to it, when there are any.
- `call` takes `--a.b value` for one field of an object argument, and `--args-file` for arguments kept in a JSON file.

### Changed
- `tools` lists tool names by group, short enough for an agent's shell tool to show in one reply. `--long` prints the full listing with descriptions.
- `call` returns once its work is done: it waits for `play_mode_play` and `play_mode_stop` to finish changing mode, and follows a job to its result. `--no-wait` returns the first answer, and `--wait-timeout` sets how long to wait; running out exits 4.
- `verify` prints the source lines around the first five compile errors.
- The bundled skill is a table of common tasks and a PowerShell template that runs several calls in one command.
- `component_type` accepts full type names, and when it is omitted the one component that has the property is used. A C# property name such as `mass` resolves to its serialized name, and a name that matches nothing lists the nearest ones.
- `console_read_logs` takes several severities, such as `error,warning`.
- Object arguments accept a JSON object sent as a string, and vector arguments accept `1,0,2` and `[1,0,2]`.
- A scene path without a leading `/` that does not resolve from the scene roots finds a uniquely named object anywhere in the scene.
- `test_results` reports `total`, the tests that ran without the skipped ones, and `ranAny`, whether any test ran.
- Compile errors from `execute_code` give the line and column in the snippet.
- `execute_code` snippets can use `UnityEngine.SceneManagement` and `UnityEditor.SceneManagement` without a using directive, and `Object` means `UnityEngine.Object`.

### Fixed
- `call` refused JSON whose double quotes Windows PowerShell had removed, even when it held only numbers. Such JSON is rebuilt now; with a word in it, it is still refused, since the quotes decided whether that word was a string.
- `call` dropped words left after the tool name without saying so.
- `verify` reported a test run that matched no test as a pass. It fails now with `tests: none matched`.
- A call that reached the Editor while it was going down for a domain reload failed with `server_stopped` although it never ran. `call`, `verify` and the waits send it again, and `call` also retries while the restarted server is not yet accepting the connection or its new token.
- `reflect_read` failed on a reference to a destroyed object. It reports `null` now.

## [4.3.3] - 2026-09-14

### Changed
- `scene_browse_hierarchy` marks a node whose children `max_depth` stopped it above with `childrenNotShown`, the count a filter already put there. `max_depth` carries a default, so an unfiltered read of a deep scene used to end on nodes that are not leaves without the caller having asked for anything, and nothing in the reply told them apart from leaves. A `fields` allowlist keeps the key for the same reason it keeps `instanceId`: how much a reply leaves out is not a field of the object, and a walk narrowed for size is the one whose nodes would otherwise read as complete.

### Fixed
- `scene_browse_hierarchy` answered a filter that matched nothing the same way whether the scene held no such object or the walk stopped above it, because a filter drops the nodes it did not match and with them every record of where it stopped. `belowMaxDepth` on the reply counts what it never reached, on a diff as well as a tree. `search_query` takes a property value and reads the whole scene, where this takes a depth.
- `upgrade` could sit with nothing running and nothing to show. It read the installer's output to the end of the stream, which waits for every handle on that pipe, and a process the installer leaves behind inherits one and holds it for as long as it lives. The child's own output is complete once it exits, so what is left is someone else's pipe and is waited on for two seconds rather than indefinitely.
- `install.ps1` ended with "You cannot call a method on a null-valued expression" before it downloaded anything, in the Windows PowerShell console that the README's one-liner is meant to be pasted into. It read the machine's architecture from `RuntimeInformation`, a name that resolves inside PSReadLine's own assembly there; the property it wanted does not exist on that one, and reading a static property that is not there yields nothing rather than failing. The architecture comes from the environment now, and that property is read only as a cross-check. It has been this way since 4.0.0, for anyone whose console loaded the PSReadLine that Windows ships.

## [4.3.2] - 2026-09-13

### Changed
- `verify`, `jobs --wait` and `mcp-stdio` reconnect only to the project path they selected. When not exactly one Editor has that path open, they stop with the reason and the way to switch. Thanks to @meiiie for the first fix in [#42](https://github.com/isuzu-shiranui/UnityMCP/pull/42).
- A command run inside a Unity project folder that no running Editor has open stops with exit code 3, instead of going to whichever Editor happens to be open.
- `mcp-stdio`, `setup --mcp` and `update --project` select a project by exact name or by path only.
- `--project` given a path (`.`, `../Game`, or any value with a slash) resolves it against the working directory and selects only the project at that path.
- `doctor --fix` leaves an entry whose URL matches a running Editor but whose token differs, because another project's Editor can hold that port, and suggests `setup --mcp` instead. The Regenerate dialog and the docs name it too.
- On macOS and Linux, the Editor logs an error rather than a warning when it cannot restrict the token and descriptor files to their owner.
- The EditMode test script refuses a `-ProjectPath` it did not create, and records the operating system it ran on.
- `update` installs the CLI before it changes any project, so a release whose CLI cannot be installed is never written into a manifest.
- `scene_browse_hierarchy`, `ui_hit_test` and `asset_broken_references` now build hierarchy paths with less overhead per object: each name is read from the Editor once, and names repeated among siblings are numbered without being looked up again.
- The release publishes `server.json` to the MCP registry, which until now was done by hand after every release.

### Fixed
- After losing its Editor, `verify`, `jobs --wait` or `mcp-stdio` could carry on in another project that matched the original name.
- `--project .` could select another project whose name contains a dot.
- `doctor --fix` could write a token into a Claude Code entry for a folder that differs only in case.
- `verify --raw` reported `ok: true` when a step stopped part-way, and printed no summary when the token kept being rejected.
- `verify --test` could pass when failed or inconclusive tests fell beyond the Editor's 200-result limit, because skipped tests used up that limit. The verdict is now determined by the counts for the whole run, and `--raw` adds `tests.inconclusive` and `tests.truncated`. Thanks to @meiiie for the fix in [#41](https://github.com/isuzu-shiranui/UnityMCP/pull/41).
- Under WSL, a descriptor that a crashed Windows Editor left behind was listed as running.
- A state directory given with a trailing separator, or one descriptor reached twice, listed its Editor twice.
- A prerelease such as `4.3.1-1` was read as newer than `4.3.1`, so `update` refused to move a project to the release.
- `scene_create` replaced the open scenes before it found that the folder was missing or that the path was a folder, and wrote over a scene already at the path. A path that is not a `.unity` file under `Assets/` or `Packages/` is now refused before anything changes, too.
- The MCP registry entry started the package without `mcp-stdio`, so a client that followed it got the help text.
- On macOS and Linux, the token and descriptor files were readable under the default permissions until chmod ran after they were written.
- The Settings window trimmed spaces and quotes from PATH entries on macOS and Linux, where they are part of the directory name.
- `setup --mcp` said only that a running Editor was needed when `--project` matched nothing.
- The winget submission check took a pull request's title as proof that a version had been submitted.
- `install.ps1` could leave the downloaded file open when the hash provider failed to start.
- A job wait inside `verify` that recovered from a rejected token counted that rejection against the next one.
- `--file` given a file that cannot be read ended the CLI with an unhandled exception. It now exits with code 2 and says why.
- `verify` and `jobs --wait` accepted a `--timeout` of `NaN`, `Infinity` or a value too large for a timer, and then failed with an exception.
- `update --release` moved projects to the newest release rather than the named one, and left a CLI already on the newest where it was. The named release is now the target for both, including an older one, and a value that is not a version is refused before any manifest is written.
- A second `render_capture_ab` started while one was still running could leave renderers switched off. It is now refused until the first one finishes.
- `gameobject_set_transform` applied the position even when the rotation or scale in the same call was invalid.
- A hierarchy path did not resolve back to an object whose name contains `/` or ends in `[n]`. Those characters are now escaped with a backslash. `ui_hit_test` and `asset_broken_references` now report paths in the same form, with an index where a sibling name repeats.
- Over MCP, `job_status` returned a job's result at any size. It is now held to the size limit of the tool that ran the job.
- `update` could install a newer CLI than the version it moved the projects to, when a release had come out since it last checked.
- `update` treated a project whose `Packages/manifest.json` could not be read as one that does not use the package, and exited with 0.
- A server stopped by hand started again on the next domain reload when "Auto-start on launch" was on.
- The Register button in the Settings window froze the Editor until `setup --mcp` finished. It now runs in the background and reports a timeout or a failing exit code.
- `prefab_create` wrote over a file at its path that Unity had not imported yet.
- `gameobject_create`, `gameobject_set_transform` and `prefab_instantiate` accepted `NaN`, infinity and values outside the float range.
- When two open projects' paths differed only in case, such as `Game` and `game`, a command run inside them went to whichever Editor was listed first. It now takes the project whose case matches the working directory, and stops with exit code 3 when neither or both do.
- `update` took the release check's cached answer, which stands for six hours, so for most of a day after a release it reported that release as the version already installed. It now asks GitHub, which also means a check that failed while the network was down no longer stands as "no release" for six hours.
- `upgrade --release V4.3.1`, with an uppercase V, asked for a tag GitHub does not have and downloaded nothing.
- `update` printed the `CLI` heading twice.
- `upgrade` left the agent skill on disk at the version it replaced, because the check that rewrites it ran in the outgoing executable and found its own copy current. It now runs through the executable that was just installed.
- A CLI installed as a dotnet tool was told a release was out without being told that nuget.org indexes one a few minutes later, so `dotnet tool update` could answer that the newest version was already installed.
- The Settings window kept saying the CLI was not found after its own Install button installed one, until Preferences was closed and opened again. That row has a Refresh button now.

## [4.3.1] - 2026-09-12

### Changed
- A CLI installed with winget is left to winget, and one installed as a dotnet tool to
  `dotnet tool update`. `upgrade` and `update` print that command instead of replacing the
  executable, which would make winget refuse to upgrade or uninstall it, and refuse `--release`
  rather than ignore it. Until the CLI has been updated that way, `update` moves each project's
  package only as far as the version the CLI runs, so the two keep matching.
- `doctor` says how the running CLI was installed and which command updates it, and the notice
  after each command names the same command.
- The Settings window also looks for the CLI where winget puts it: winget's folder of links, and
  the package folder winget adds to PATH when it cannot create a link. An Editor started before
  winget changed PATH does not find either on its own PATH.

### Fixed
- `update --dry-run` said it would install the new release over a CLI installed as a dotnet tool.
- The Settings window finds the CLI in a PATH entry written in double quotes.
- `install.ps1` says why it could not read the downloaded executable, and waits for security
  software that still has it open, instead of failing on Windows PowerShell 5.1 with "You cannot
  call a method on a null-valued expression". ([#38](https://github.com/isuzu-shiranui/UnityMCP/issues/38))
- The READMEs and the setup guide say that `dotnet tool install -g IsuzuUnityCli` needs the .NET 10
  SDK. An older SDK cannot read the package and reports that it has no DotnetToolSettings.xml.

## [4.3.0] - 2026-09-12

### Breaking
- Over MCP, a reply larger than its tool's `MaxResultSizeChars` is refused with `isError` instead of being sent.
- Replies no longer carry `structuredContent`. The text content holds the same JSON.
- `capture_screenshot`, `reflect_read` and `gpu_readback` are no longer marked read-only, so clients stop retrying or auto-approving them.
- An argument a tool does not declare is refused instead of ignored.
- `asset_export_package` names its destination `destination` rather than `file`, which the CLI keeps for itself.
- JSON-RPC requests are checked more strictly: `id: null`, and `params` or `arguments` that are not objects, are refused.
- CLI: an option the command does not have, and an option missing its value, are refused with exit code 2. An option given twice is sent as a list.
- `console_read_logs` leaves the stack trace out unless `stack_trace` asks for it, and cuts each entry's file path to its last three segments. Twenty exceptions cost 612 tokens rather than 1,692, and the entry still names its file and line.

### Added
- Twelve tools:
  - `project_settings` and `scene_settings` read and change project and scene-wide settings.
  - `material_create`, `animator_create`, `animation_clip_create` and `animation_clip_write_curves` create the assets the editing tools work on. Overwriting keeps the asset's GUID.
  - `animator_set_parameter` drives a parameter on a running Animator.
  - `asset_export_package` writes assets to a `.unitypackage`. A failed export leaves an existing file untouched.
  - `asset_broken_references` finds references whose target is gone.
  - `search_query` runs a query through the Editor's own search.
  - `render_stats` reports what the last frame cost.
  - `editor_state` answers while the main thread is busy.
- `inspect_write` sets object references, grows arrays, and takes layer masks by name.
- `inspect_read` returns an array's elements, up to 20.
- `material_read` takes `property`, `object_paths` and `group`.
- `capture_screenshot` takes `camera` and `focus`. With `focus`, a capture of the game or scene view that would not show the object is refused.
- `scene_browse_hierarchy` reports `childrenNotShown` on a filtered parent, and takes `object_path` to walk one branch instead of the whole scene.
- `console_read_logs` takes `stack_trace`.
- `play_mode_step` takes `animators`, `play_mode_status` reports `frameCount`, and `animator_inspect` reports a running Animator's state.
- `gameobject_create` takes `collider: false`.
- A job id and a `scene_browse_hierarchy` snapshot id carry the domain they were made in, so an id kept across a reload names nothing rather than someone else's work.
- `scene_browse_hierarchy` refuses `since` against a snapshot that covered only one page, instead of reporting everything outside that page as removed.
- CLI: `tools <name>` prints one tool, and `doctor` reports version skew, newer releases and which executable is running.
- Preferences > Unity MCP shows whether a client is registered, and can register one.
- `render_capture_ab` captures the frame, captures it again with the named objects hidden, and
  reports what changed alongside how much changes on its own. Two captures of an unchanged scene
  are not identical — animation, water, particles and temporal anti-aliasing all move between
  frames — so a difference smaller than that movement means nothing, and neither picture shows
  that. The two numbers are measured over the same number of frames so they can be compared. The
  objects are put back before the call answers, and also when it is cancelled or the domain
  reloads, which hiding them from `execute_code` cannot promise.
- `render_capture_buffer` saves one of the pipeline's intermediate targets — depth, normals,
  motion or opaque — as a picture. A foam, fog or outline pass reads the depth texture rather than
  the finished frame, and the two are not the same silhouette. Depth comes back as grey shading
  plus the nearest and farthest distance in metres, so a pixel can be read as a number. The
  capture happens inside `endCameraRendering`, because the globals are pooled and reading one
  after `Camera.Render` returns hands back a released target: every pixel zero, which on a
  reversed-Z buffer is the far plane and reads as a correctly captured empty scene. A buffer the
  pipeline is not producing is refused by name with the setting that turns it on.
- `isuzu-unity-cli jobs <id> --wait` polls a job to its end and prints only its last answer,
  exiting 0 when it completed and 1 when it failed or was cancelled. `--timeout` gives up waiting
  without stopping the job.
- `memory_usage` weighs the loaded objects and splits them by whether the project owns them. That
  split is the answer: an Editor's own render targets and icon atlases are routinely the largest
  textures in memory.
- `build_report` reads the report Unity writes beside the Library, so what a build contained and
  weighed can be answered after the output is gone: the summary, a row per asset type, the heaviest
  assets with their paths, and the slowest build steps. `compare_with` takes a second report and
  says what appeared, what grew, and by how much — the only form of the question that answers why a
  build got bigger, and one nothing else in the ecosystem does.
- `render_profile_frame` samples a window of frames and reports where the time and the garbage
  went: CPU total, main thread, render thread and GPU as a median and a worst frame, plus the bytes
  allocated per frame and how many allocations. Name your own ProfilerMarkers to sample them
  alongside. About 240 tokens. Draw call and triangle counts stay in `render_stats`. A frame-timing
  counter the manager is not feeding is named in `silent` rather than reported as zero, because a
  zero there is indistinguishable from a frame that cost nothing.
- `shader_batching_check` reports whether the SRP Batcher can keep a shader's material data on the
  GPU, and names the shader variable that stops it when it cannot. One incompatible shader breaks
  the batch for everything drawn with it, and nothing in the Editor reports that outside the Shader
  Inspector, one shader at a time. `scope: scene` checks everything the open scenes draw with and
  answers in about 280 tokens. It is refused on the built-in pipeline, which has no batcher, and a
  shader that failed to compile is reported as such rather than given a verdict that would mean
  nothing.
- `ui_hit_test` answers why a click never reaches a uGUI element. It lists what is under a screen
  point in the order the event system sees them, names what covers the element you asked about, and
  reports the elements under the point that cannot be hit at all with the reason for each: Raycast
  Target off, an inactive object, a CanvasGroup that blocks nothing, a Canvas with no
  GraphicRaycaster. A full answer costs about 200 tokens. It needs play mode, because
  `EventSystem.current` is only set while the game runs; outside it every point reports nothing
  under it, which reads like a correctly-answered question about a broken UI. The tool ships in an
  assembly constrained on com.unity.ugui, so a project without that package loses the tool rather
  than failing to compile.
- `isuzu-unity-cli update` brings the CLI and every project's copy of the package to the newest
  release. The two are published under one version and the release refuses to publish them apart,
  but on a machine they drift anyway: `upgrade` replaces the CLI, and the package is updated
  somewhere else entirely. Four of the six ways the package can be installed cannot be updated
  from the CLI — a working copy, a folder under `Packages/` that Unity loads in preference to the
  manifest, and anything VCC or ALCOM manages — and each is refused by name with the step that
  does move it. `--dry-run` says what would change.
- `package_resolve` makes the Package Manager read the manifest again without waiting for the
  Editor to regain focus. Resolving reloads the domain, so it answers before the reload rather
  than during it: a call in flight when the domain goes is lost, and a caller waiting on one is
  waiting for something that will not arrive.
- Every command says once, on stderr, when a newer release exists. It is read from what `doctor`
  or `update` last found out and never fetched: a whole `call` finishes in about twenty
  milliseconds and asking GitHub carries a five-second timeout, so a check on the way out of every
  command would be the slowest thing the command did.
- Preferences names a newer release too, and shows the package version beside the Unity version.
  It reads the same file the CLI wrote. This package still makes no outbound request of its own,
  which is also why the answer appears only on a machine where the CLI has run.
- The Preferences page, the README and the illustrated setup guide are available in Vietnamese
  (#34, thanks @meiiie). A Preferences string with no Vietnamese entry draws in English, so a new
  one does not wait on a translation.

### Fixed
- A VRChat project no longer logs a fatal error for this package on every Editor start. ([#36](https://github.com/isuzu-shiranui/UnityMCP/issues/36))
- `upgrade --release vX` installs a named release. `--version` only printed the CLI's version.
- A `gameobject_create` refused for a bad parent or position no longer leaves the object in the scene.
- A `timeline_create_clip` refused for its `control_source` or `animation_clip` leaves neither an empty clip on the track nor an exposed reference on the director.
- `timeline_set_track` no longer rewrites the `.playable` when only a binding changes.
- `inspect_read`, `inspect_list` and `inspect_write` find inactive objects and `/Name[1]` paths.
- `inspect_list` includes properties a custom Inspector draws, such as a HingeJoint's `m_ConnectedBody`.
- `inspect_write` without `component_type` writes to the GameObject instead of listing its components.
- Integer properties refuse a value outside their type's range instead of storing a clamped one.
- An instance id that does not fit in an int no longer resolves to a different object.
- CLI: a whole number keeps its digits. An instance id past 2^53 was carried as a double, and the call answered about whichever object the rounded id belonged to.
- `verify` fails when the Editor is already running tests instead of reporting that run's results, and `verify --test --test-mode play` no longer skips the tests.
- `verify` counts a test that ended inconclusive as a failure. It was listed as one and exited 0.
- The MCP stdio bridge answers a request once. A stream that broke after a payload had gone out put a second reply under the same id.
- `asset_export_package` refuses a destination that names an existing folder. It appended the extension to the folder's own name and wrote the package beside it.
- A stopped server refuses a call instead of answering 500, which a client repeated until its retry budget was gone.
- `recorder_add_track` cleans up when Timeline cannot create the clip, instead of leaving the track and its settings inside the asset.
- Console entries logged from a snippet no longer carry this server's call path.

### Changed
- The agent skill is a short guide plus two reference pages, all ASCII.
- The CLI prints `truncated` and `next` when a listing stopped early.
- `inspect_write` warns when Play Mode will discard a scene change.
- Request bodies over 8 MiB are refused with 413.
- `inspect_read` and `inspect_list` carry a reply ceiling, so a component with many array fields is refused over MCP rather than filling the caller's context.
- `input_pointer` caps `frames_per_step` at 1000. The work a drag schedules is steps times frames per step, and only the first of the two was bounded.
- The notice on a still-running call tells Unity's own progress window apart from a dialog that is
  asking something. Both are dialogs by every test the window enumerator applies and both carry
  buttons, so the advice to answer one read as if pressing it would let the call through. A
  progress window clears when the work behind it finishes, and answering it abandons that work;
  the one whose message says Unity is waiting for its own code to finish is the call you made, and
  nothing outside the Editor can interrupt it.
- The version skew warning reports any difference between the package and the CLI, not only a
  difference in the major. They ship as one version, so 4.0.0 against 4.3.0 is three releases of
  tools and fixes the older half does not have — the case that stayed silent while only the major
  was compared.

## [4.2.0] - 2026-09-09

### Breaking
- `project_assemblies` no longer returns `fullName`. It held the assembly name and version that
  `name` and `version` already carry, followed by the same `Culture=neutral, PublicKeyToken=null`
  on almost every row. Dropping it halves the reply: 24,350 tokens to 12,248 on a project with 249
  loaded assemblies. Read `name` and `version`.
- A `fields` list that matches nothing on the entries returned is refused with `invalid_params`
  instead of answered with empty objects. Three tools took the same parameter and did three
  different things with a name that matched nothing — empty objects, everything but the
  identifier, or the filter ignored altogether — and none of them said anything was wrong. The
  error names the fields the entries do carry. `console_read_logs` takes `t`, `m`, `f` and `l`,
  which its description now says.
- Thirty tools declare arguments their handlers already refused to work without: `asset_info`,
  `asset_create_folder`, `asset_move`, `asset_delete`, `asset_reimport`, `reflect_read`,
  `reflect_find_type`, `render_compare`, `build_player`, `scene_open`, `prefab_create`,
  `prefab_instantiate`, `gameobject_add_component`, `gameobject_remove_component`,
  `input_pointer`, nine `animator_*` tools and six `timeline_*` tools. A client that validates
  arguments against the schema will now refuse these calls up front rather than sending them to
  be rejected. Arguments wanted only in some situations — `input_pointer`'s `to`, `material_set`'s
  `value`, the `timeline_*` clip selectors — stay optional.

### Fixed
- A screenshot taken through the CLI is written to a file and the reply carries the path. Printed,
  the base64 is read as text: about 89,000 tokens for an 825x845 capture against 940 as an image.
  The picture is now found wherever the tool puts it — at the top of the reply, under `result`
  when it arrives through `job_status`, or under `capture` when `input_replay` takes one — rather
  than in two fixed places. `--raw` prints through the same path; it used to return before the
  picture was moved.
- `input_replay` with `then_capture` and no `capture_path` sent the PNG as base64 over MCP as well
  as the CLI: 80,216 tokens as a text block against 785 as an image. It reached an MCP client as
  `type: "text"` because the endpoint looked for the picture in two fixed places and the capture
  sits under `capture`.
- An MCP reply carried the base64 twice, once as an image block and once inside
  `structuredContent`. A capture's reply is halved, from 169,806 characters to 85,021.
- `project_packages` with `include_registry` returned the whole registry however small a `limit`
  was asked for, because the registry half was built outside the paging. `limit: 2` returned 175
  registry entries and 29,214 tokens; it now returns two, with `registryCount` naming the total.
- `inspect_write` with no `component_type` listed the object's components and wrote nothing,
  reporting a result rather than a failure. A read or a write with no component named now targets
  the GameObject itself, which is what those tools describe. The components view answers a listing.
- `inspect_list` ignored `offset` and `limit` when a `component_type` was named, returning every
  property whatever was asked for.
- `console_read_logs` compared an unknown `type` against each severity in turn and matched none,
  so the filter narrowed nothing and every entry came back. `type: "ERROR"` is now refused.
- `capture_screenshot` scaled an explicit `width` or `height` down to `max_size`, which their
  descriptions say they override: 2048 came back as 1024 with nothing said. They are now honoured,
  and an edge past 4096 is refused rather than quietly shrunk.
- `timeline_inspect` discarded `include_clips` when it followed a Control track into a child
  timeline, so a caller asking for no clips got them anyway from the nested one.
- A refusal raised inside `console_read_logs`, `scene_browse_hierarchy` or `inspect_*` was folded
  into that tool's generic failure message, so a wrong argument read as the Editor being
  unreadable and a caller retried instead of correcting what it sent.

### Changed
- `console_read_logs` keeps the stack frames that name a file and a line, and replaces the rest
  with a count and the assemblies they came from. Cutting each message at 500 characters spent the
  budget on the test runner rather than the test: on a fifty-entry read, none of the fifty kept a
  frame that could be opened, several severed mid-path. Paths are cut to their last three
  segments. `test_results` reports a failure's trace the same way.
- `editor_log_tail` folds lines whose shape repeats, keeping the first whole and counting the
  rest, and applies the same stack trimming. A line reporting a problem is never folded. The
  default read drops from 14,341 tokens to 3,335, and the 2,000-line cap from 110,059 to 54,822.
- `editor_log_tail` gained `since`, which takes the `position` a previous reply returned and
  answers with what the log has gained since. Checking the log after an action costs 105 tokens
  rather than reading the tail again.
- Ceilings where a reply's size followed the project rather than the request: `reflect_read` walks
  at most 2,000 nodes, four levels deep, 200 items per collection, and cuts a string at 4,000
  characters — depth and item count multiply, so neither bounds a reply on its own.
  `gpu_readback` caps `samples` and `histogram` at 256; `animator_inspect` reports 120 states and
  24 transitions each; `asset_info` lists 200 dependencies; `render_camera_info` reports 50
  cameras. Each says what it left out and how many there were.
- `render_camera_info` matches `name` as a case-insensitive substring. Exact matching selected one
  camera or none, so a caller looking at a group had no way to ask for less than all of them.
- `project_packages` leaves out `author` when nobody filled it in, rather than three empty strings
  on every row.
- `maxResultSizeChars` is documented as what it is: a hint published in `_meta` for the client to
  act on. Nothing in the package measures a response or cuts one, so a tool can and does answer
  above its own stated number.

## [4.1.1] - 2026-09-09

### Changed
- The registry entry moved from `io.github.isuzu-shiranui/unity-mcp` to
  `dev.shiranui-isuzu/unity-mcp`, verified against the domain rather than the GitHub account.
  The registry orders search results by name, and a search for "unity" is capped at 100: under
  the old namespace this sat at 97 of them, behind every entry whose name merely contains
  "comm**unity**". Under the new one it sits at 6. The name a package is published under is the
  only lever on that, so it is worth the version this costs. The `mcp-name` marker the NuGet
  README carries moves with it, which is what proves the two belong to the same owner.
- The registry description names what the tools address — scenes, prefabs, assets, shaders,
  Timeline, tests, builds — so a search for any of those reaches it. Capped at 100 characters.

## [4.1.0] - 2026-09-09

### Breaking
- A `scene_browse_hierarchy` node no longer carries `id`. It held the same value as `instanceId`,
  written from the same expression, and every other tool emits only `instanceId`. Read
  `instanceId`; a `fields` allowlist naming `id` now selects nothing.
- A node leaves out any key sitting at its default — `active` true, `tag` Untagged, `layer`
  Default, `missingScripts` zero. On a scene of 523 objects those four were 24 KB of a reply that
  said nothing by carrying them. In a reply that was not narrowed by `fields`, a missing key is
  at its default; under an allowlist it is missing because it was not asked for, and the two
  readings do not mix. Code that reads `node["tag"]` unconditionally, or deserialises into a
  type whose `Active` defaults to false, has to change.
- The CLI no longer indents JSON when its output is piped or redirected. Indentation was 2.8x
  the bytes of a large reply and whatever reads it pays for the whitespace: a 523-object
  hierarchy printed as 346 KB where the same content packs into 124 KB. A terminal still gets
  indentation, because a person is reading it, and `--compact` forces the packed form there too.
  Anything parsing the CLI's output as JSON is unaffected; anything matching its text is not.

  Together the three take a 523-object hierarchy from 346 KB to 74 KB, and from 87,563 tokens
  to 38,975.

### Added
- Every `scene_browse_hierarchy` reply carries a `snapshotId` naming the state it describes, and
  `since` takes one back: the reply is then what differs from that state — added, changed and
  removed, flat rather than nested, with a count of the rest. An unchanged scene answers in
  107 bytes where the full tree takes 84 KB.

  The caller holds its own place. A snapshot is never consumed and never moves, so a second
  client reading the same scene cannot swallow the changes the first is waiting for, and a reply
  that never arrives leaves the last id usable — the retry reports the same difference rather
  than nothing. Objects are followed by instance id, so a rename reads as one change instead of
  a removal and an addition.

  `removed` names what left this result, which is not the same as destroyed: renaming an object
  out of a name filter, deactivating one under `active_only`, or moving one past `max_depth` all
  put it there while it sits in the scene. A node in `changed` replaces the one held under that
  id rather than merging into it, because a key it does not carry is at its default.

  Refused rather than answered wrongly: a snapshot compared against different filters (everything
  the narrower walk leaves out would read as removed), a diff with `limit` or `offset` (a window
  cannot be diffed), and a snapshot the Editor no longer holds. A `fields` allowlist always keeps
  `instanceId`, because the comparison is built on it.
- A node carries `siblingIndex`. A path carries an index only where a sibling name repeats, so
  without it swapping two differently-named siblings changed nothing any reader could see — and
  sibling order decides draw order under a Canvas.
- A node in a diff carries `parentInstanceId` and `scene`. A diff arrives flat, so the two things
  a tree states by its shape have to be on the node instead; without them a root moving between
  two open scenes read as unchanged. A nested reply leaves both out, because `scenes` groups by
  scene and `children` names the parent.
- `--compact` on the CLI prints JSON without indentation, for a terminal.

### Fixed
- An option that takes no value no longer swallows the token after it. `--compact projects` lost
  the command and `call --compact <tool>` lost the tool name, and in both the flag then read as
  unset. `--raw`, `--yes`, `--fix`, `--no-skill`, `--help` and `--version` had the same trap.

## [4.0.6] - 2026-09-08

### Added
- A `server.json` at the repository root, so this can be published to the official MCP registry.
  An agent looking for a way to drive Unity searches that registry before it searches the web,
  and this was not in it. The entry describes the NuGet package as a stdio client, which is what
  it is: the Editor serves MCP itself, and the CLI bridges a client's stdio to the endpoint the
  Editor publishes. The registry's `remotes` form does not fit, because it requires a publicly
  reachable URL and this one is on the loopback interface.
- The README the NuGet package ships carries an `mcp-name` marker. That is how the registry
  proves the package and the registry entry belong to the same owner.

## [4.0.5] - 2026-09-08

### Fixed
- A refused connection says what it usually means. The Editor stops serving while it rebuilds its
  domain, which any script change starts, so a call made in those few seconds comes back as though
  nothing is there. The CLI said `Retry budget exhausted: ECONNREFUSED` and left the reader to
  guess; it now says the Editor is probably rebuilding and the same call usually works shortly
  after. The agent skill says the same thing, and says not to fall back to reading the code
  statically or to re-run setup, because the registration is fine.
- The skill also says that this reaches every client at once: two agents on one project both lose
  the connection when either of them edits a script, so the one that did nothing sees it too.
  Transcripts show an agent reading that as its own setup being broken.
- The English pages sent readers to ALCOM's "Repositories page under Resources". ALCOM has no
  Resources section; its own English locale calls the sidebar item Packages and the tab
  Repositories. The Japanese pages were already right.

### Changed
- The first screen of both READMEs says the two things people search for and could not find
  there: that any Unity project will do and a VPM repository is published for VCC and ALCOM, and
  which clients this has been checked with. The client names had appeared once, as lowercase
  argument values, a hundred lines down.
- `package.json` gains `claude`, `cursor`, `codex`, `vpm` and `vcc` as keywords.

## [4.0.4] - 2026-09-05

### Fixed
- `console_read_logs` reported compilation warnings as errors. Its flag table called bit 13
  `kStickyError`; there is no such flag. Bit 13 is `kStickyLog`, which marks an entry the
  Console keeps when the user clears it by hand, and Unity leaves it out of its own
  `kErrorLogFlags`. The compilation pipeline sets it beside `kScriptingWarning` for asmdef and
  versionDefines problems, so those came back as errors, vanished under `type: "warning"`, and
  were counted as warnings by the `warnings` field of the same reply. An agent checking whether
  compilation failed was told it had. Bit 20 was listed from the managed `ConsoleWindow.Mode`
  rather than the native flags these are read from, and is gone too. A test now compares the
  whole set against the Editor'''s.
- `console_read_logs` says when the Console window is withholding entries. 4.0.2 changed
  `ConsoleCommandHandler`, which answers `console_get_count`, and its note said both console
  tools were covered; `console_read_logs` reaches the Console through `LogReader`, which was
  not changed. That reply also contradicted itself: `total` came from the filtered
  `LogEntries.GetCount` while `errors` and `warnings` came from the unfiltered
  `GetCountsByType`, so a Console with its Log toggle off could report a total smaller than the
  severities printed beside it. The arithmetic and the wording now live in one place both paths
  call, and a test covers the read path.
- `animator_audit` takes `path`, not `asset_path`, and the agent skill said `asset_path`. The
  unknown argument was dropped and the call failed with `invalid_params`, while every other
  `animator_` example on the page worked, so the tool looked broken.
- Both guide pages said a project without Timeline and Recorder publishes 75 tools. It
  publishes 77; reaching 75 also needs the Test Framework absent, and Unity installs that by
  default. The READMEs and the tool tables already stated the condition correctly.
- Whether a backup may be discarded is one question now: does the config beside it still hold
  anything. Five shapes had reached it as "nothing to remove" while the copy held everything — a
  config that does not parse, a TOML that does not parse, a zero-byte file, whitespace or a byte
  order mark, and an object with nothing in it. Emptiness is judged after parsing rather than by
  size, and a TOML of only comments counts as empty too.
- A reply's `image` is sent as a picture only when it holds one. The field name is not a promise:
  a tool answering with an asset path had that path taken out of its text and delivered as image
  data. The PNG signature settles it, and only the ten base64 characters it fixes on its own are
  compared — the eleventh varies with what follows, so a longer prefix would reject real images.

  a backup it is the second case.
- The guard that keeps a backup beside an unreadable config now holds for Codex's TOML as well.
  Reading a file's bytes says nothing about whether they parse, and a config that does not parse
  is exactly the one whose copy is the only way back.
- A config edit that failed keeps the backup it would have needed. The sweep of leftover files ran
  whatever happened to the edits before it, so a write that could not complete took the copy that
  could have restored it.
- A config reached through a symbolic link stays a link. Renaming over one replaces it with a
  plain file and leaves whatever it pointed at untouched, so a config kept in a dotfiles
  repository was detached by the edit — a regression from 4.0.3, which wrote through it.

- A capture fetched through `job_status` is an image, not a wall of base64. Answered inline the
  PNG sits at the top of the reply; through a job it sits under `result`, because that reply is
  the job's detail rather than the tool's own, and the conversion looked only at the top. The
  same screenshot arrived as an image when the Editor was idle and as text when it was busy.
- `uninstall` leaves the backup beside a config it cannot read. A config that fails to parse
  reads as "no entry to remove", so the run took away the one copy that could restore it — other
  servers and settings included — and reported success. Not existing and not being readable are
  different answers now.
- The temporary file a write uses is named per process and per call, and is removed when the
  rename does not happen. A fixed name is one two concurrent writers race for, where the loser
  renames the winner's content over the config; a temporary left behind is a second copy of every
  secret in the config, under a name nothing looks for.
- A backup that could not be deleted is reported rather than swallowed, and a config an agent
  keeps its per-project entries in is swept for one whether or not any Editor is running. With no
  Editor known, the file whose location needs no discovering was the one never looked at.

- The per-repository `.mcp.json` and the project-scoped configs are swept for a leftover backup
  too. The sweep was hooked into the helper the other configs go through, and those two do not.
- A backup left by an interrupted run is found by the next one. Discarding it only on the success
  path meant the run that found no entry to remove — which is exactly the run after one that was
  interrupted — walked past the file holding the token. It is listed in the uninstall plan and
  removed with it, and `doctor` names it.
- `uninstall` takes away the copy the write kept. Making config writes safe gave every caller a
  backup of the file as it was, and on the removal path that is the config with the entry still
  in it, bearer token and all — so the credential this command exists to remove survived in a
  file beside it. The backup is also created with the same owner-only permissions as the config.
- A duplicate key below the root took `doctor` down. Forcing the dictionary at parse time covered
  the root object only, because `JsonObject` builds one per object, and the first code to walk
  the nested maps hit the throw outside the filter that handles it. Every object is touched now.

- Fetching a failed job reported the fetch as having failed. A failed job'''s detail carries its
  message under `error`, which is the shape a handler uses to report its own failure, so the
  check added earlier in this version read a successful `job_status` as a failed call and threw
  away the status, the id and the label the caller asked for. A payload carrying `status` is
  reporting on something else'''s outcome and is left alone now.
- A job kept only the message it failed with. Answered inline a tool'''s failure carries a code and
  an HTTP status, so `window_occluded` is told apart from a fault; through a job both were
  dropped. The detail carries `errorCode` and `httpStatus`.
- A tool that reports failure by returning it was delivered as a success when the call became a
  job. `execute_code` failing to compile read as a failure when Roslyn was warm and as a success
  when it was cold, because the result was nested under `result` where the convention no longer
  applied. A job whose result reports a failure is a failed job.

- Writing an agent's config no longer truncates it in place. `File.WriteAllText` overwrites the
  real file, so it passed through every size from near zero on its way to the new content, in the
  location the agent reads from, with no second copy anywhere on disk. Interrupting that window
  cost the whole file: for Claude Code that is the login, all of the project keys, every tool
  grant and the prompt history, none of it reconstructable. The new content is written beside it
  and renamed over it, which is atomic on Windows and on POSIX, and the file it replaces is kept
  as `.isuzu-bak`. Codex's TOML was written the same unsafe way and goes through the same path
  now.
- Two configs killed the process instead of being reported. A string holding a lone surrogate is
  legal JSON and cannot be encoded as UTF-8; duplicate keys are legal JSON too, and `JsonNode`
  accepts them and throws only when the dictionary is built on the first lookup, deep inside a
  caller. Both now come back as `skipped <agent>: …` with the config untouched.

- Play mode never started on an Editor without focus, which is the state an agent drives it in.
  `play_mode_play` answered that play mode would start on the next frame and scheduled the change
  with `EditorApplication.delayCall`. Nothing keeps an unfocused Editor ticking once the request
  that woke it is answered — the loop waker watches the dispatcher queue and the frame sequencer,
  and a delayCall is in neither — so the next frame did not come, and the call was a reported
  success that did nothing. Play, stop, pause and unpause run through the frame sequencer now,
  and each takes effect within four seconds on an unfocused Editor.
- `doctor` reports what a v3 install left behind: the old skill folder, and the old MCP entry.
  That entry names a node script `npm uninstall -g` has already removed, so the client fails to
  spawn it at every launch, and neither `doctor` nor `uninstall` mentioned it. The migration
  guide says to delete it by hand, which does not help someone who runs `doctor` to find out
  what is wrong.
- Removing an entry takes the containers it emptied. A migrated config kept a project key
  holding nothing but an empty `mcpServers`, permanently. The agent's own top-level map is left
  alone either way, because absent and empty are not the same thing to the program reading it.
- `uninstall` left the registration, and its bearer token, in `~/.claude.json` on a machine set
  up before 4.0.4. It looked for the entry only at the key this version writes, found nothing,
  listed nothing, and exited successfully. What stayed behind was a credential for an endpoint
  that runs arbitrary C# in the Editor.
- `doctor` called that same un-migrated entry healthy. Normalising both sides of the comparison
  fixed the lookup and, as a side effect, made a key Claude Code cannot read match the running
  Editor, so the one entry that needed moving was reported as the good one. It is now named as
  filed where Claude Code does not read it, and `doctor --fix` moves it and takes the old key
  away, which also fixes `upgrade`, since that ends by running `doctor --fix`.
- A tool result of the form `{"error": "message"}` reached MCP clients as a success. The REST
  path promoted it to a 400; the MCP path, which is what every MCP client speaks, wrapped it as
  a completed call and never set `isError`. `capture_screenshot` with no scene view,
  `console_read_logs` when the reflection is unavailable and every failure `console_get_count`
  and `console_clear` report this way were all delivered as though they had worked. Both
  transports read the convention through one method now.
- `capture_screenshot` answered a bad `save_path` with a 500 when capturing a panel and with a
  handled error when capturing a camera. The panel path had no `catch`, so the IO exception
  escaped as an internal error on a tool declared `Safe`, which is the one shape a client
  retries. Writing the file now fails with `save_path_unusable` and a 400 on both paths.
- A test walks every `readonly` field holding a reflected Unity member and fails when one no
  longer resolves. There are 45 of them, reaching APIs Unity does not make public, and nothing
  in the compiler checks their names. Running it across the version matrix is what turns a
  Unity rename into a failing test rather than a tool that answers wrongly.
- Tool descriptions a model reads before choosing arguments: `execute_code` said to write every
  type in full when seven namespaces are already imported, `animator_add_layer` explained a
  default of 0 that belongs to Unity rather than to the tool, which creates the layer at 1, and
  `scene_open` stated its refusal over unsaved changes without the additive exception its own
  sibling `scene_create` documents.
- Both guide pages implied the Recorder tools need only the Recorder package. They need Timeline
  as well. The 4.0.1 note described the install-button fix as though it applied everywhere; only
  the Windows branch downloads the script first.

- The READMEs and the client guide say where Claude Code has to be started. The server is
  filed under the Unity project'''s own path, which is what lets one machine hold several Unity
  projects at once, and a session started anywhere else does not see it. Nothing said so.
- The version badge in both READMEs still read 4.0.0.
- `setup --mcp --agent claude-code` registered the server where Claude Code never looks, on
  Windows. Claude Code keys its `projects` map with forward slashes; `Path.GetFullPath` returns
  backslashes, and the entry was filed under a key Claude Code had not written and does not
  read. Setup reported success, `doctor` reported the dead entry as matching the running Editor,
  and the server never appeared. The key is normalised now, `doctor` compares through the same
  normalisation, and setup takes away the entry an earlier build left behind.
- The READMEs said `[McpTool]` has four properties. It has eight, and `Group` is the only way to
  put a tool in the group `tools/list` filters by.
- The Preferences button is labelled Install, not "Install CLI", and it is drawn only while the
  CLI is missing from PATH. Six documents said otherwise.
- `execute_code` already imports `System`, `System.Collections`, `System.Collections.Generic`,
  `System.Linq`, `System.Threading.Tasks`, `UnityEngine` and `UnityEditor`. The tool tables told
  readers to write every type in full.

## [4.0.3] - 2026-09-05

### Fixed
- The agent skill covers the tools 4.0.0 added. `SKILL.md` is what Claude Code and Codex read to
  learn what this can do, and it named none of the twelve `animator_` tools, neither
  `editor_dialog_list` nor `editor_dialog_press`, nor `input_pointer`, `definitions_list` or
  `scene_browse_hierarchy --missing_scripts`. A tool absent from the skill is a tool an agent
  does not reach for. The dialog pair mattered most: its own section, "The Editor stopped
  responding", offered only `health`, `jobs` and `editor_log_tail`, so the way out of a modal
  dialog was missing from the one page a stuck agent reads.
- The NuGet listing shows what the package is. `dotnet tool search` returned the SDK's
  placeholder `Package Description`, the assembly name in place of an author, and no licence,
  project link or tags. The csproj now carries a description, `Authors`, `PackageTags`,
  `PackageLicenseExpression`, `PackageProjectUrl`, `RepositoryUrl` and the README.
- Package Manager's Documentation link points at the getting started guide rather than the
  repository root, and `keywords` no longer names one AI client. The package works with Claude
  Code, Claude Desktop, Cursor, Codex, the Gemini CLI and VS Code.

## [4.0.2] - 2026-09-05

### Fixed
- `console_get_count` says when the Console window is withholding entries. Unity's `LogEntries.GetCount` answers with that window's own filter applied: its
  Error, Warning and Log toggles and the text in its search box. A project with 25 entries
  reported 9 with the Log toggle off and 0 with anything typed in the search box, and neither
  answer said why. An agent checking whether something failed was told nothing had. The reply
  now carries `hiddenByConsoleFilter` and a sentence naming the cause, derived from
  `GetCountsByType`, which ignores the filter. Nothing in the user's Console window is changed
  to produce it: a tool that reads should not rewrite the window it reads from.

The other half of this was already closed. `console_set_filter` is deliberately not a tool
because setting that filter narrows every later read, and the note in `ConsoleTools.cs` records
it. What remained was the same filter set by hand, by the person at the Editor.

## [4.0.1] - 2026-09-05

### Fixed
- The install line the READMEs and the getting started guide print now runs. `install.ps1`
  carried a UTF-8 BOM, and `irm` hands `iex` a string whose first character is U+FEFF, so
  `param()` was no longer the first statement and PowerShell refused the whole script with a
  parse error on its first parameter. The file is ASCII, so the BOM bought nothing. CI checks
  both install scripts for one now, because they are parsed rather than displayed.
- The Install CLI button in Preferences now opens a terminal. It ran the same one-liner through
  `Process.Start`, and security software refuses to create a process whose command line
  downloads and runs a script in one expression, returning access denied to the caller.
  Windows Defender records it as `Trojan:Win32/Commando.A!ml` against the command line, not
  against any file. The
  button fetches the script and hands the terminal a path instead, which also leaves the script
  on disk to read when an install fails. That is the Windows branch; macOS and Linux still
  pipe the script into the shell, where nothing refuses it.

Neither path had been exercised against a real release before 4.0.0 existed. The CLI binary is
unchanged from 4.0.0.

## [4.0.0] - 2026-09-04

### Breaking
- The CLI binary and command are renamed: `isuzu-unity-mcp` is now `isuzu-unity-cli`.
- The npm package `@shiranui_isuzu/unity-mcp` and the Node MCP server (`unity-mcp-ts`) are removed.
  The Editor serves MCP itself at `http://127.0.0.1:<port>/mcp` over Streamable HTTP.
- Removed: the tools `unity_list_clients`, `unity_set_active_client`, `unity_get_active_client`;
  the `target` parameter on every tool; the `code_execute` MCP prompt; the interfaces
  `IMcpCommandHandler` and `IMcpResourceHandler` (write a `[McpTool]` method instead).
- Removed: the v2 HTTP routes `/command`, `/resource`, `/read_logs`, `/execute_code`,
  `/browse_hierarchy`, `/capture_screenshot`, `/play_mode`, `/inspect`, `/hlsl/errors`; the
  `/proxy` ProjectApi route; the environment variables `MCP_DESCRIPTOR_INTERVAL`,
  `MCP_HEALTH_INTERVAL`, `MCP_RELOAD_RETRY_MAX_MS`, `MCP_PROJECT_API_PORT`.
- Removed: the settings `clientInstallationPath` and per-handler enable/disable; the `/health`
  fields `handlers[]` and `resources[]` (`/health` now reports `mcpUrl`, `preferredPort`,
  `portMismatch`, `toolCount`); the npm installer window (Tools > Unity MCP > Installer).
- `inspect_list`, `inspect_read` and `inspect_write` take `object_path` instead of
  `game_object_path`. Every other tool that addresses a scene object already used that name.

### Added
- A component whose script Unity cannot resolve is named `<missing script>` rather than reported
  as null, `scene_browse_hierarchy` and `inspect_list` count them per object, and
  `scene_browse_hierarchy` takes `missing_scripts: true` to return only the objects carrying one.
  That is what a removed package leaves behind, and it was previously indistinguishable from any
  other null.
- The package carries its own `LICENSE.md`, and `package.json` names the licence and links to the
  documentation, the changelog and the licence. Installing by git URL brings only this directory,
  so the licence has to travel with it.
- The release publishes to NuGet through trusted publishing: nuget.org trades the workflow's
  OpenID Connect token for a key that lasts an hour, so no API key is stored anywhere.
- Blocking dialogs are reported instead of looking like a hang. `/health` carries `mainThread`
  (`stalledMs`, the visible dialog's title, message and buttons on Windows), and a call that is
  still running because a dialog is up says so in its job envelope, in `job_status` and over MCP.
  `editor_dialog_list` reads the dialog; `editor_dialog_press` (destructive, `confirm` required)
  presses a button from outside the Editor. The CLI prints the notice while it waits.
- `isuzu-unity-cli`. The binaries in the release, and the ones the install scripts place, are
  native (.NET NativeAOT) and need no Node and no .NET runtime. The `dotnet tool` package is an
  ordinary .NET 10 tool and runs on the runtime that ships with the SDK you install it with.
  Install with `install.ps1`, `install.sh`, `dotnet tool install -g IsuzuUnityCli`, or a
  GitHub Releases binary (`isuzu-unity-cli-win-x64.exe`, `-osx-arm64`, `-osx-x64`, `-linux-x64`,
  verified against `SHA256SUMS`).
  A call takes about 20 ms end to end on Windows: the binary is native code, the Editor is
  reached over a plain loopback socket instead of a general HTTP client, and the descriptor is
  read without the serializer's set-up. `UNITY_MCP_TRACE=1` prints where the time goes.
- `isuzu-unity-cli.mcpb`, a Claude Desktop Extension bundle in the GitHub release. It carries the
  Windows, macOS and Linux binaries, declares all three platforms, installs by double-click, and
  asks only for the Unity project name.
- A VPM repository at `https://unity-mcp.shiranui-isuzu.dev/vpm.json`, so VCC and ALCOM install
  the package without a Git client on `PATH`, which is what Unity's git URL route requires. The
  release attaches the package as `jp.shiranui-isuzu.unity-mcp-<version>.zip`, and
  `scripts/build-vpm.sh` derives the listing from the releases themselves when the site deploys:
  every release carrying that zip is one version in it, described by the `package.json` inside
  that zip, so earlier versions stay installable without being stored anywhere.
- `isuzu-unity-cli verify`: recompile, wait out the domain reload, collect compiler errors, run the
  tests (`--test`, `--filter`, `--assembly`, `--category`, `--no-compile`) and read the console in
  one call. Exit code 0 success, 1 compile errors or test failures, 4 `--timeout` (300 s). `--raw`
  prints JSON.
- `isuzu-unity-cli setup` installs the agent skill for Claude Code and Codex; `setup --mcp` also
  registers the MCP endpoint from the running Editor's descriptor. Flags: `--agent
  claude-code|claude-desktop|codex|cursor|gemini|vscode`, `--scope user|project` (project scope
  writes `.mcp.json` with `${UNITY_MCP_TOKEN}`, never a raw token), `--no-skill`, `--project <name>`.
- `doctor --fix`, `upgrade [--version vX.Y.Z]`, `mcp-stdio --project <name>` (stdio bridge for
  Claude Desktop), `tools --group <name>[,<name>]`, and the environment variables
  `UNITY_MCP_STATE_DIR` / `UNITY_MCP_HOST` for a CLI in WSL2 reaching an Editor on Windows.
- Preferences > Unity MCP opens on a checklist of what is done and what is left: whether the
  server is listening, whether the CLI is on `PATH`, and the client registration that has to
  be made either from the page or with `isuzu-unity-cli setup --mcp`. Below it are the MCP URL,
  the token, and a ready-to-paste config snippet for Claude Code, Cursor, Codex, Gemini CLI,
  VS Code or the Claude Desktop stdio bridge. The settings and the help links sit behind
  foldouts, since most projects never change a setting. "Install CLI" opens a terminal running
  the install script.
- Every setting carries a tooltip, and the two that can be given an unusable value say so:
  an `HTTP Port` outside 1024-65535 cannot be bound, and a `Sync wait` below 250 ms is raised
  to the floor the server enforces. Both were accepted silently before.
- A screen-read capture is refused with `window_occluded` when another application is in front of
  the Editor. The grab reads the desktop, not the window, so the picture would have been that
  application's window, and it goes on to whatever the image is sent to. `game` and `scene` render
  through the camera and are unaffected. The views that read the screen are `inspector`,
  `hierarchy`, `project`, `console` and every view whose name ends in `_window`; the security page
  and the tool description had listed only the panels. A window of the same Editor covering the
  target is not detected, so a floating Package Manager still returns the wrong part of the screen.
- A capture failure now carries its own code and status. `McpScreenshotException` did not derive
  from `McpToolException`, so `ToolInvoker` turned every one of them into `tool_failed` with a 500.
  A refusal read as a fault in the Editor, and a client that retries safe calls repeated it for its
  whole budget.
- `JToken` and `JValue` arguments declare every JSON type rather than `object`. A schema-validating
  client could not send `inspect_write`'s own worked example, which passes a number. The four
  `animator_` arguments of that shape were affected too. A test now checks every published example
  against the schema its tool declares.
- The Preferences page draws in Japanese when the Editor is set to Japanese, and `uiLanguage`
  pins it either way. That page is the only translated surface: tool descriptions, the text a
  tool returns and the CLI output stay in English, because a model reads them to decide what
  to call.
- MCP endpoint: stateless; protocol revisions 2025-11-25, 2025-06-18, 2025-03-26; `tools/list`
  carries `readOnlyHint` / `idempotentHint` on safe tools and `destructiveHint` on destructive
  ones; `tools/call` returns `structuredContent` alongside text and tool errors as `isError`
  results; GET and DELETE answer 405; a foreign `Origin` answers 403.
- Tool groups `diagnostics`, `authoring`, `rendering`, `timeline`, `build`, `code`, `input`, from
  the name prefix or `[McpTool(Group = ...)]`. `?group=a,b` on the MCP URL or `GET /tools?group=a,b`
  filters `tools/list`; calls are never filtered. Discovery rejects an unknown group and rejects
  `UndoGroup` on a `MainThread = false` tool.
- `job_status`, a safe tool that answers while the main thread is busy.
- Animator Controller tools. `animator_inspect` reads a controller named by asset path or
  reached through any component on a scene object that points at one, which is how a character
  keeping one controller per body layer is reached without this package knowing that component.
  Without a `layer` it reports the parameters and one line per layer and no states, because a
  twenty-layer controller has hundreds of them. `animator_audit` reports what the Editor never
  mentions: parameters nothing references, states with no motion, states unreachable from the
  default state, layers with no states, duplicate layer names, transitions with neither a
  condition nor an exit time, and Write Defaults mixed within one layer with the majority and
  the states that disagree. Ten editing tools cover layers, states, transitions, parameters and
  Write Defaults across a whole layer: `animator_add_layer`, `animator_remove_layer`,
  `animator_add_state`, `animator_remove_state`, `animator_set_state`,
  `animator_set_write_defaults`, `animator_add_transition`, `animator_remove_transition`,
  `animator_add_parameter`, `animator_remove_parameter`. Each is one undo step. A controller is
  a shared asset, so a write reaches every scene and character using it, and the `.controller`
  file is written before the call returns; undo restores the controller in memory, not the file.
- `material_read` and `material_set` take `object_path` and `slot`, so a material can be reached
  through the scene object that draws it instead of only by its asset path. Reading reports every
  material slot on the renderer with its shader and its property count, and naming a `slot` returns
  that slot's property values. A shader that is missing or unsupported is named in `shaderProblem`,
  which is what makes an object magenta. Writing goes to the shared material, never to a
  per-renderer copy.
- Defined tools: a JSON file under `%LOCALAPPDATA%\UnityMCP\tools\<projectHash>\` or
  `...\tools\shared\` adds a tool without C#. Kinds: `probe` (reflection reads with root notations
  `@type:`, `@scene:`, `@id:`, `@selection`, `@sceneview:camera` and a `changes` mode), `script` (a
  `.cs` file receiving a `JObject`, re-read on every call), `sequence` (a chain of tool calls with
  `{{stepId.json.path}}` templating). Files are watched; `GET /tools?refresh=1` forces a rebuild;
  `definitions_list` reports what loaded and why something did not. Declared input types and enums
  are checked at call time (`invalid_params`); a `script` compile error answers
  `script_compile_error` (400); a `sequence` that contains a destructive step is destructive itself,
  may contain multi-frame steps such as `input_replay`, and mutual references between sequences are
  refused at load.
- Input tools `input_pointer` (drags spread over frames with `steps` / `frames_per_step`),
  `input_key`, `input_record` (writes `%LOCALAPPDATA%\UnityMCP\recordings\<projectHash>\<name>.json`)
  and `input_replay` (`then_capture` chains into `capture_screenshot`), through the Editor's GUI path.
- Preferences setting `keepEditorAwake`; `/health` reports `loopWaker` as `on-demand`, `always` or
  `unavailable`.

### Changed
- `capture_screenshot` says in its own description, and the docs say, that a panel capture reads
  the screen: an application in front of the Editor is in the image and in whatever the image is
  sent to. `game` and `scene` are rendered by Unity and carry nothing else.
- `prefab_apply` now requires `confirm: true`. It rewrites the prefab asset, reaches every
  instance of it, and is not undoable.
- `detailedLogs` starts off. Each request and each start and stop step went to the Unity console,
  and those lines come back through `console_read_logs` to the agent driving the Editor. Warnings
  and errors are logged either way, and the line naming the bound URL is always logged. The
  settings live in Unity's preferences folder and are shared by every project on the machine, so a
  machine that already saved them keeps its own value; turn it off in Preferences > Unity MCP.
- The Editor main loop is woken while a request waits, so an unfocused Editor answers in a few
  milliseconds instead of up to about 100 ms per call.
- The port is derived from the project path into 27200-27999. Preferences `HTTP Port` 0 uses the
  derived port; a positive value pins it. If the port is taken, the server scans for a free one and
  reports `portMismatch` in `/health`, the descriptor and a Preferences warning.
- The bearer token is fixed per project under `%LOCALAPPDATA%\UnityMCP\tokens\`
  (`~/.local/share/UnityMCP/tokens/` on macOS/Linux, owner-only on Unix). Preferences has a
  "Regenerate" action; run `isuzu-unity-cli doctor --fix` afterwards.
- Descriptors carry `mcpUrl`, `preferredPort`, `portMismatch` and `mcpProtocolVersions`.
- Window names `scene_view_window`, `game_view_window`, `inspector`, `hierarchy`, `project`,
  `console`, `window:<title>` are shared by `capture_screenshot` and the input tools.

### Fixed
- A request that was in flight when the listener closed for a domain reload logged an error to
  the console on every script compile, and `console_read_logs` handed it to the agent as if the
  project had failed.
- `test_run` on an EditMode run refuses with `scene_dirty` when an open scene has unsaved changes.
  The runner would otherwise stop at the Editor's save dialog, which blocks every tool while the
  call has already answered `started`. `force: true` restarts after a run that never reported.
- `test_run` and `test_results` were absent from every project that did not list this package in
  `testables`, because their assembly was constrained to `UNITY_INCLUDE_TESTS`. It is now constrained
  on the presence of `com.unity.test-framework`, so `verify --test` works in an ordinary project.
- `console_read_logs` with `type: error` or `type: warning` returned no entries while the counts
  said otherwise. The classifier tested the wrong mode bits: a `Debug.LogError` sets the scripting
  error flag and a compiler error the compile error flag, neither of which is bit 0.
- Unity 2022.3 compiles again; `render_pipeline_info` reports `batchingStatic` as null there
  (#20, #21, @takara2314).
- Unity 6.5 and later: `instanceId` is a JSON string (an EntityId can exceed 2^53); `instance_id`
  accepts a string or an integer.
- The Settings window no longer freezes the Editor when open during a domain reload.
- `timeline_inspect` detects a Control track that loops back to its own timeline on 6.5.

### Migration
| v3 | v4 |
|---|---|
| `isuzu-unity-mcp <cmd>` | `isuzu-unity-cli <cmd>` |
| `npm i -g @shiranui_isuzu/unity-mcp` | an install script, or `dotnet tool install -g IsuzuUnityCli` |
| `{"command":"node","args":[".../build/index.js"]}` | `{"type":"http","url":"http://127.0.0.1:<port>/mcp","headers":{"Authorization":"Bearer <token>"}}`, or `claude mcp add --transport http` |
| `target` parameter to select an Editor | one URL per project |
| `unity_list_clients` | `isuzu-unity-cli projects` |
| skill `isuzu-unity-mcp` | skill `isuzu-unity-cli` (`setup` removes the old folder) |
| Preferences npm installer window | Preferences "Install CLI" button |

### Verified
EditMode suite on 2022.3.22f1, 6000.0.35f1, 6000.5.10f1. CLI: `dotnet test` in `isuzu-unity-cli/`.

## [3.3.0] - 2026-07-31

### Added
- **Timeline tools**, for the video and live work these projects are for: `timeline_inspect`
  reports a director's tracks, clips and bindings, and — the point — follows Control tracks into
  the child timelines they drive, recursively. A live stage is routinely a root timeline whose
  Control clips each start a character or effect timeline several layers down, and a tool that
  stops at the first layer cannot see where anything happens. `timeline_evaluate` moves a director
  to a time or frame and evaluates it in the Editor without entering Play Mode, so
  `capture_screenshot` and `render_compare` can check one exact frame.

  Their own assembly, constrained to `UNITY_TIMELINE`: a project without `com.unity.timeline`
  loses the two tools rather than failing to compile. `timeline_evaluate` saves and restores the
  director's update mode, so scrubbing in the Editor does not leave it unable to advance under Play.

  `UnityMCP.Editor.Timeline.Tests` covers this against a fixture whose nested structure the test
  defines — a Root timeline whose Control clip drives a Child timeline with an Activation track —
  checking that the nesting resolves to the driven object, the child's tracks and clip timings come
  back, `nest_depth` names the child without expanding it, a director evaluated to frame 60 reads
  back at 2.0s, and the update mode is left as it was found.

- **Worked examples on the tools whose argument shape is not obvious.** Declared on `[McpTool]` and
  published as the input schema's `examples`, which is standard JSON Schema and where a model looks
  to see the shape rather than infer it. Added to the five tools where the parameter list can state
  a rule but not demonstrate it: arguments that constrain each other (`recorder_add_track`'s
  `camera_tag` only means something with `source=tagged_camera`), alternatives that cannot both be
  given (`timeline_edit_clip`'s `duration` and `end`, `timeline_shift_clips`'s `by` and `to_time`),
  a value whose type the schema can only call "any" (`inspect_write`), and the one-call form of
  nesting a timeline (`timeline_create_clip`'s `control_source`). Each is parsed while the catalogue
  is built, and a malformed one fails that tool's registration rather than shipping a broken schema.

### Fixed

- **A cross-model review of the Timeline editing tools found eleven defects; ten are fixed here and
  the eleventh is now refused rather than guessed.** Most were places where the code broke a rule the
  rest of it follows.

  The one that could lose work: `timeline_create` checked for an existing timeline with a typed load,
  which returns null for an asset of any other kind — so a path holding a material was reported free
  and then overwritten. It now checks for any asset at all.

  Four were mutations that ran before everything had been validated, so a refused call left part of
  its change behind: a clip moved by `start` before `end` was checked, a track created before its
  binding was resolved, a mute applied before the same, and a timeline asset written before the
  GameObject meant to host its director was resolved. All of them now resolve and validate first.
  Note that resolving the *path* was not enough — the failure that actually happens is "this object
  has no Animator", so the component is resolved too, which for a track that does not exist yet
  means reading the required type from `[TrackBindingType]`.

  Two were holes in the lock policy: a child track could be added to a locked group, and deleting a
  group deleted locked tracks inside it, which made a lock avoidable by deleting its parent.
  Deleting a group also left its children's bindings on the director, pointing at tracks that no
  longer existed.

  Three were the code not holding itself to its own standard: `timeline_shift_clips` did not read
  back what it wrote although single-clip editing does, and both track paths and `at_time` picked
  the first match silently where name collisions were already an error. Ambiguity is now refused in
  all three.

  The last was a false claim: the rollback after a failed clip creation ignored whether the deletion
  succeeded and reported the track clean regardless.

- **Server instructions, and per-tool hints for clients that defer tool definitions.** A client with
  a large catalogue no longer loads tool definitions upfront — it loads the names and the server's
  instructions and searches for the rest. With 68 tools this server is firmly in that regime, and it
  was sending no instructions at all, so the only thing a client had to go on at the start of a
  session was the tool names. It now says which kinds of work live here, in the words someone would
  use to ask for them, and lists the name prefixes first because those are what a search matches.
  Kept to 1,176 bytes: clients truncate this at 2KB.

  Two hints travel with the tools themselves, declared on `[McpTool]` and emitted into each tool's
  `_meta`, so nothing has to be configured on the client side:
  - `AlwaysLoad` keeps a definition loaded rather than deferred. Set on three tools only —
    `console_read_logs`, `scene_browse_hierarchy`, `compile_status` — the ones wanted on nearly
    every turn, where a search round trip each time costs more than the context they take. Marking
    more would put the whole catalogue back in the prompt and defeat the mechanism.
  - `MaxResultSizeChars` raises where a text result is spilled to a file instead of returned. Set on
    the four tools whose useful answer is genuinely large. Deliberately not set on
    `capture_screenshot`: the limit it would raise does not apply to image content.

  Responses now state `charset=utf-8`. Tool descriptions contain non-ASCII punctuation, and a client
  that falls back to Latin-1 on a bare `application/json` turns each em dash into three characters —
  observed while auditing the catalogue.

  Audited the rest of what a deferring client cares about and changed nothing, because it was
  already right: `tools/list` is ordered by name and stable across calls (now a spec-level SHOULD,
  for prompt-cache hit rates), no schema has a root-level `anyOf`/`oneOf`/`allOf`, all 68 tools come
  back in one page, the longest description is 440 bytes, and no description contains a surrogate
  pair.

- **Timeline editing**, so the Timeline tools are no longer one-way. `timeline_edit_clip` retimes or
  renames a clip; `timeline_shift_clips` ripples everything at or after a time so a length change
  earlier in the sequence does not have to be repaired clip by clip; `timeline_set_track` mutes,
  locks, renames and binds; `timeline_delete` removes a track or a clip; and `timeline_create`,
  `timeline_create_track` and `timeline_create_clip` build one from nothing, including the Control
  clip that nests a child timeline inside a parent.

  Two decisions shape the rest. **The result reports the value read back, not the value requested.**
  Timeline's setters are gated on capabilities a clip's asset declares and discard what they do not
  accept without raising anything — an Activation clip advertises no capabilities at all, so setting
  its speed or blend does nothing — and a caller that trusted its own request would carry on
  believing a change it never made. Anything that did not take is listed in `ignored` with the
  effective value and the reason. **And the creation tools refuse before acting when the timeline is
  not yet an asset.** Timeline writes a track into the file only if the timeline already is one, and
  offers nothing to persist it afterwards, so a timeline built in the wrong order looks entirely
  correct until the next domain reload discards it.

  Tracks are addressed by path (`Cameras/CamFront`), which `timeline_inspect` now reports for every
  track, because Timeline places no uniqueness requirement on track names and a track can sit inside
  a group. Clips cannot be addressed that way — a `TimelineClip` is not a UnityEngine.Object and has
  no id — so they are addressed by name, index or a time they cover, and every edit reports the
  clip's address again, since changing a start re-sorts its track. A locked track is refused with the
  tool that unlocks it named in the message; unlocking itself stays allowed, or the lock would be a
  one-way door.

  Reordering tracks is deliberately absent: Timeline exposes no public API for it, and the
  serialized lists behind it need a cache invalidation that is also internal, so the failure would be
  quiet. Extrapolation modes are internal-set and likewise out.

- **Recorder tools**, so a timeline can be rendered out without leaving the agent:
  `recorder_add_track` puts a Recorder track on a Timeline — movie (mp4, webm, mov) or image
  sequence (png, jpeg, exr), capturing the game view, the active/main/tagged camera or a
  RenderTexture, at a chosen resolution — and `recorder_list` reports what a timeline will record
  and where it will land. Recording is set up as a track rather than through the Recorder API
  directly because the frame rate then comes from the Timeline itself, so the recording cannot
  drift from the animation, and because the surface reached this way has stayed put across
  Recorder 2.x to 5.x.

  `recorder_add_track` declared an undo group without recording anything, so it claimed an undo it
  did not provide: Timeline registers the track and clip it creates, but the recorder settings object
  is created by the tool and would have been left inside the .playable after the track was undone
  away. It registers that object now, and a test undoes a real call and counts the objects in the
  file to confirm nothing is left behind.

  Omitting `output_path` writes to a `Recording` folder beside `Assets`, named after the timeline.
  An explicit absolute path needed a workaround: Recorder splits it into Root=Absolute plus the
  directory in `Leaf`, but leaves its internal `absolutePath` null and only falls back to `Leaf`
  while that field *is* null. Unity deserializes a null string as `""`, so the domain reload on
  entering Play Mode made the root resolve to empty and the recording landed in the project folder
  — silently, with the correct path still reported back. The tool now pins that field so the
  destination survives the reload, and refuses the recording if it cannot, rather than writing
  somewhere the caller did not ask for.

  Their own assembly, constrained to `UNITY_RECORDER` and `UNITY_TIMELINE`. Verified two ways.
  `UnityMCP.Editor.Recorder.Tests` puts the settings back through Unity's serializer — the step a
  domain reload performs, and the one that broke the absolute path — and checks the destination,
  format, resolution and camera source survive it. Separately, a nested stage was rendered end to
  end: a root timeline whose Control clip drives a child timeline holding three Activation-tracked
  cameras and an Animation track spinning a cube, out to a 1920x1080 mp4, checked by decoding every
  frame — 180 frames, 180 distinct, exactly 6.000s. An earlier run of that same stage reported the
  right resolution, fps and frame count while being frozen for 5.5 of its 6 seconds, so the frame
  content is what the check looks at.

- Compiles and runs on Unity 6.5, which made the int instance-id API obsolete-as-error. The ten
  call sites that identified an object go through one `EntityIdCompat` helper that uses
  `EntityId` on 6.5+ and the int API below it. The wire contract is unchanged: the field is still
  `instanceId` and still a JSON number, widened from int to long so a 64-bit id is not truncated.
  Verified by running the EditMode suite on three Editors — 6.0 and 6.3 on the int path, 6.5 on
  the EntityId path — 163 passing on each. The version boundary is 6.5, not 6.2: `EntityId.ToULong`,
  `FromULong` and `objectReferenceEntityIdValue` do not exist on 6.3, established by compiling
  against it.

### Changed
- The release refuses to publish Editor sources that no recorded test run covers.
  `scripts/run-editmode-tests.ps1` runs the EditMode suite in a real Editor and writes an
  attestation naming the sources it ran against; the release compares that against the sources
  being published. No runner here has a Unity licence, so nothing automated compiled a line of
  C# — a regression could have reached npm without a single test having run.

  The attestation names the sources rather than the commit, so a documentation change still
  releases without re-running anything, while any edit to a `.cs` or `.asmdef` requires a fresh
  run.

### Known
- The package does not compile on Unity 6000.5. `Object.GetInstanceID()`,
  `EditorUtility.InstanceIDToObject` and `SerializedProperty.objectReferenceInstanceIDValue`
  became obsolete-as-error there and the package has not been migrated to `EntityId` — ten call
  sites across six files. Found by the script above on its first run, which had picked the
  newest installed Editor. The tested version is now pinned to 6000.0.x and recorded in the
  attestation.

## [3.2.0] - 2026-07-28

Thirty-four tools, taking the count from 23 to 57. Until now the only way to
change anything was `execute_code`, which is not on the undo stack, cannot
declare its idempotency, and costs a round trip whenever a type name is guessed
wrong. The rendering tools were chosen from what a real pipeline port actually
did over and over, not from what looked useful.

### Added
- **Authoring.** `gameobject_create` / `_delete` / `_reparent` / `_duplicate` /
  `_set_transform` / `_set_active` / `_add_component` / `_remove_component`,
  `asset_find` / `_info` / `_create_folder` / `_move` / `_delete` / `_reimport`,
  `scene_list` / `_open` / `_save` / `_create`, `prefab_create` / `_instantiate` /
  `_apply`. Every mutation is on the undo stack, so one call is one Ctrl+Z.
- **Builds.** `build_settings`, `build_player`, `build_switch_target`. A cold
  build crosses the synchronous window and comes back as a job; an incremental
  one answers inline. Unity Hub is deliberately not wrapped — an uninstalled
  target says so and gives the Hub CLI command to run.
- **Rendering and shaders.** `render_compare` reports how two captures differ in
  numbers rather than pictures; `render_pipeline_info` reports both the graphics
  and quality-level pipelines, because the second overrides the first;
  `render_camera_info` exposes the view, projection and GPU projection matrices
  so a value read off a screenshot can be checked against one computed on the
  CPU. `shader_errors`, `shader_info`, `material_read`, `material_set`.
- **Live state.** `reflect_read` and `reflect_find_type` read private members by
  path; `gpu_readback` reads a buffer or texture back and reports its range,
  mean, zero count and histogram rather than its contents.
- `capture_screenshot` takes `save_path`, writing the PNG to disk and returning
  the path. Comparing two inline captures costs most of a context window, which
  defeats the point of having a comparison tool.
- `scene_browse_hierarchy` emits `path`. Without it, a caller who had just
  browsed the hierarchy had to guess at the identifier every other tool takes.
- Scene edits made during Play Mode carry a `playModeWarning`. They succeed,
  report truthfully, and are reverted on exit; asset edits made at the same
  moment survive, and nothing distinguished them.

### Fixed
- **One tool call is one undo step.** `ToolInvoker` captured the undo group
  without incrementing first, so every call in a session shared a group and each
  collapse merged everything recorded since — a single Ctrl+Z reversed the whole
  conversation. Present since 3.0.0, and invisible to any test that made one
  call.
- **Editor window captures were upside down.** Every Inspector, Hierarchy,
  Project and Console screenshot came back mirrored top to bottom. The DIB was
  requested top-down while `LoadRawTextureData` expects bottom-up.
- `render_compare` leaked a texture per failed call when the second image was
  missing, and reported a mismatched pair as `tool_failed` because it read the
  sizes after destroying them.

### Changed
- Mutating a GameObject returns what the operation was about rather than
  everything about the object. The transform comes back from the tools that
  move it and the component list from the tools that change it.
- Tests: 94 to 163. The new ones are shaped around repetition and boundaries,
  because every defect above was correct once and wrong afterwards.

## [3.1.0] - 2026-07-28

### Added
- `test_run` and `test_results` drive Unity's test runner. `test_run` returns as soon as the
  run is queued, because a run holds the main thread for its whole duration; `test_results` is
  declared `MainThread = false` so it can report counts and failures during exactly that window,
  when no other tool answers. State is mirrored into `SessionState`, so a PlayMode run's domain
  reloads do not lose it — a run that was interrupted says so rather than reporting "running"
  forever.
- These two live in their own assembly, `UnityMCP.Editor.TestRunner`, constrained to
  `UNITY_INCLUDE_TESTS`. A project without `com.unity.test-framework` loses the two tools
  instead of failing to compile the package, and no dependency is pushed onto consumers who
  do not want it.

### Fixed
- `/health` advertised a hand-written version that had already fallen behind the package, the
  exact failure its own comment warned about. The version is read from the package manifest
  now; the literal that remains is only for an assembly loaded outside a package, and CI
  checks that one too.

### Removed
- The `501` stubs for `POST /test/run` and `GET /test/results`, now that the tools exist.

## [3.0.0] - 2026-07-27

A breaking release. Tools are declared once, in the Editor; the TypeScript server forwards
what it finds rather than keeping its own copy.

### Breaking
- Tools are renamed and the multi-action endpoints are split per action:
  `console.getLogs` -> `console_read_logs`, `/inspect` with a `mode` argument ->
  `inspect_read` / `inspect_list` / `inspect_write`, `/play_mode` with an `action` argument ->
  `play_mode_status` / `_play` / `_stop` / `_pause` / `_unpause` / `_step`.
- Every request requires a bearer token, published in the Editor's descriptor file.
- UDP discovery is gone. Editors publish a descriptor file; clients read it.
- MCP resources are withdrawn. `project_assemblies` and `project_packages` cover the same
  ground as tools; the TypeScript resource handlers had posted to an endpoint the Editor never
  registered, so they had never worked.
- `unity_listClients` and friends are snake_case; `unity_connectToProject` is removed as an
  alias of `unity_set_active_client`.
- `console_set_filter` is not exposed as a tool. Setting the console's search filter is
  persistent Editor UI state that silently narrows every later read: with a filter set,
  `console_read_logs` returned 1 entry instead of 21 and `console_get_count` reported
  `errorCount` 0 next to `logCount` 23. An agent checking for errors would have concluded
  there were none. The `console.setFilter` command endpoint remains.
- Five settings are removed. All of them looked like controls and governed nothing: the UDP
  toggle never stopped the broadcaster, port persistence was unconditional, and
  `reloadRetryMaxMs` was documented as being read from `/health`, which never published it.

### Added
- `[McpTool]` and `[McpArg]`: a tool is a static method, and its JSON Schema is derived from
  the signature. `GET /tools` publishes the catalog.
- Attributes declare retry classification, whether the main thread is needed, whether the call
  is destructive, and an Undo group.
- `MainThread = false` tools, `/health`, `/jobs` and `/tools` are served off the main thread,
  so they answer while the Editor is busy. `/health` reports queue depth.
- Work slower than `syncWaitMs` (3 s) returns a job id: `GET /jobs`, `GET /jobs/<id>`,
  `POST /jobs/<id>/cancel`.
- `editor_log_tail` reads `Editor.log` from disk and works while the Editor is wedged.
- `compile_status` and `compile_request` replace the `/compile/*` stubs.
- `execute_code` accepts `code_base64`, caches compilations by source hash, serializes return
  values structurally, and reports rather than awaits an incomplete Task.
- The npm package is scoped: @shiranui_isuzu/unity-mcp, with a single isuzu-unity-mcp
  command. An unscoped unity- name in the public registry reads as official Unity tooling,
  and the unscoped unity-mcp is already taken by an unrelated project that also installs a
  binary called unity — Unity's own CLI command. unity-mcp-server is taken twice over.
  The scope says who owns this without anyone having to check.
- The installer fetches the server from npm, pinned to this package's version.

### Fixed
- The port scan never scanned. It caught only `HttpListenerException`, but the Editor runs on
  Mono, whose `HttpListener` is implemented over managed sockets, so a busy port arrives as a
  `SocketException` and aborted the loop on its first candidate. A second Editor, or the same
  Editor rebinding after a domain reload, started no server at all with nineteen free ports in
  the range. Related to the AssetImportWorker race worked around in 2.1.1 (#13), which treated
  a symptom of the same defect.
- A ten-second main-thread timeout returned 504 while leaving the work queued, so the side
  effect landed anyway and a retry ran it twice.
- The queue lock was held across execution, so one slow call stalled every other request.
- `Access-Control-Allow-Origin: *` was sent on every response, letting any web page the user
  had open POST to `/execute_code` and run arbitrary C# in their Editor.
- Targets resolved by first-hit, so asking for "MyGame" with "MyGame Sandbox" also open
  depended on registration order and could send a write to the wrong project.
- The Editor did not stop its server on quit, leaving a stale descriptor behind.
- `execute_code` returned `ToString()`, so a list came back as a type name; loaded one
  un-unloadable assembly per call; and never refreshed its metadata references.
- Two bundled Roslyn Scripting assemblies were never referenced and are removed (160 kB).

### Notes
- Build exclusion is asserted in CI rather than left to convention: every assembly definition
  must be Editor-only, and every source file and binary must live under an `Editor/` folder.
  The package compiles and runs arbitrary C#, so reaching a player build would be a remote
  code execution hole. Nothing reaches a player today, Development Build included, because no
  runtime assembly exists.
- Third-party notices are added for the redistributed Roslyn and .NET assemblies.
- CI now type-checks, lints, tests and builds on every pull request; previously nothing ran.

## [2.1.1] - 2026-07-16

### Fixed
- Removed `System.Private.CoreLib.dll` and `System.Runtime.Loader.dll` from `Editor/Plugins/` — they conflicted with Unity's Mono runtime and broke Scene view left-click drag (#14, thanks @pandrabox)
- MCP server no longer starts in AssetImportWorker / batchmode processes, which raced the main Editor for the HTTP port and caused `SocketException` (#13, thanks @Lasagnoa)

---

## [2.1.0] - 2026-04-24

### Added
- MCP tool `unity_execute_code` — built-in code execution via MCP (previously sample-only)
- MCP prompt `code_execute` — C# code templates for `unity_execute_code`
- `UnityConnection.sendToEndpoint(path, body, opts)` — transport for handlers calling non-/command endpoints
- `/capture_screenshot` supports Editor panel capture via `view` = `inspector` / `hierarchy` / `project` / `console` / `game_view_window` / `scene_view_window` / `window:<title>`
- New error codes: `window_not_found`, `window_minimized`, `unsupported_platform`
- Response field `windowTitle` on `/capture_screenshot`

### Removed
- `Samples~/UnityMCPHandlerSamples/` (C# samples redundant with built-in `/execute_code`)
- `Samples~/UnityMCPHandlerSamplesJS/` (JS samples replaced by built-in MCP tool/prompt)
- Both entries from `package.json` `samples` array

### Platform notes
- Editor panel capture (inspector/hierarchy/etc.) is Windows-only in 2.1. Non-Windows returns `unsupported_platform` (501). `view=game` / `view=scene` (camera-based) remain cross-platform.

### Migration v2.0 → v2.1
- If you imported `UnityMCPHandlerSamples` or `UnityMCPHandlerSamplesJS` for code execution, remove them — functionality is now built-in.
- No API breaking changes for existing v2.0 consumers.

---

## [2.0.0] - 2026-04-24 — BREAKING

### Breaking

- **Unified response envelope** `{status, result?, error?, truncated?, next?}` across all HTTP endpoints. Old clients that parse flat response keys (e.g. `output`, `image`, `isPlaying` at top level) will break — these are now under `result`.
- **`autoRestartOnPlayModeChange` setting removed.** PlayMode transitions no longer restart the server (domain reload is handled separately via `AssemblyReloadEvents`).
- **`UnityConnection` auto-active-on-register removed.** Multi-instance + no target + no explicit `unity_setActiveClient` → `target_required` error. Single registered instance is still used automatically as a convenience.
- **ProjectApi port changed** to 27180–27189 fallback range (previously fixed 27180).

### Added

- **Context-economy params** `limit` / `offset` / `fields` on list-returning endpoints (`/read_logs`, `/browse_hierarchy`, `/inspect` list mode, `/resource`). Truncated responses include `truncated: true` and `next: {offset, limit}` in the envelope.
- **`/health` expanded**: now includes `clientId`, `uptimeSec`, `reqCount`, `handlers[]` (each with `name` and `idempotency`), and `resources[]`.
- **`ProjectApi /proxy/:name/*`** passthrough route for CLI / curl usage. Provides multi-project routing, body buffering (10 MB cap), automatic retry, and sub-path-based idempotency classification.
- **TS-side `err.cause.code` classification**: Unsafe handlers only retry on TCP pre-handshake failures (`ECONNREFUSED`, `ENOTFOUND`, `UND_ERR_CONNECT_TIMEOUT`). Post-handshake failures are fatal for Unsafe endpoints to prevent double-execution.
- **Per-handler `Idempotency` declaration** (`Safe` / `Unsafe`). Advertised in `/health.handlers[].idempotency` and cached by the TS server.
- **SessionState port persistence**: bound port is written to `SessionState` before reload and restored after, so the same port is re-bound after domain reload.
- **Race-free `Start()` order**: `SessionState` update + `running = true` before listener thread start. Rollback on thread launch failure.
- **`ProjectRegistry` 3-state model** (`healthy` / `reloading` / `unhealthy`) with configurable `unhealthyCooldownMs` (default 60s, env `MCP_UNHEALTHY_COOLDOWN_MS`). `reloading` state is TS-local estimation — no Editor-side notification needed.
- **MCP tools accept optional `target` parameter** (clientId or projectName match with full/partial precedence rules).
- **Jest tests for TS** (46 tests): ProjectRegistry UDP parse, UnityConnection retry logic, ProjectApi proxy forwarding.
- **NUnit tests for Editor**: `ListResponseBuilder` limit/offset/fields, envelope serialization.
- **TS env vars**: `MCP_RELOAD_RETRY_MAX_MS` (15000), `MCP_UNHEALTHY_COOLDOWN_MS` (60000), `MCP_PROJECT_API_PORT` (27180), `MCP_UDP_PORT` (27183), `MCP_HEALTH_INTERVAL` (10000).

### Changed

- PlayMode state changes no longer trigger server stop/restart. Only actual domain reloads (via `AssemblyReloadEvents`) cause a brief listener downtime.
- `/health` `state` field is now always `"running"` constant (listener cannot respond when down). `reloading` / `unhealthy` states are TS-local inferences.
- Handler registration uses reflection-based auto-discovery (`IMcpCommandHandler` / `IMcpResourceHandler`), same pattern as before but now also populates `/health.handlers[]`.

### Removed

- `McpServer.cs` — replaced by `McpHttpServer.cs`
- `autoRestartOnPlayModeChange` setting and all associated UI/init code
- `UnityConnection` auto-active-on-register logic (lines 60–64 of old implementation)
- Flat response bodies on all endpoints (everything is now under `.result`)

### Migration v1 → v2

1. **Update curl/client code** parsing flat response bodies to look under `result`:
   - `.returnValue` → `.result.returnValue`
   - `.output` → `.result.output`
   - `.image` → `.result.image`
   - `.isPlaying` → `.result.isPlaying`
   - `.logs` → `.result.logs`
   - All other fields: add `.result.` prefix

2. **Remove `autoRestartOnPlayModeChange`** from any stored config or settings files.

3. **Multi-Editor users**: call `unity_setActiveClient` after listing clients, or pass `target` parameter in each tool call. The implicit "first discovered = active" behavior is removed.

4. **CLI users**: prefer `http://127.0.0.1:27180/proxy/<projectName>/<endpoint>` over direct port access for reload resilience and multi-project routing.

5. **ProjectApi port**: update any hardcoded `27180` references to use discovery via `GET /projects` if the port may have shifted in the 27180–27189 range.
