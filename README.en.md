# Unity MCP Integration Framework

<!-- mcp-name: dev.shiranui-isuzu/unity-mcp -->

[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](https://opensource.org/licenses/MIT)
![Unity](https://img.shields.io/badge/Unity-2022.3%E2%80%93Unity6-black.svg)
![.NET](https://img.shields.io/badge/.NET-10-purple.svg)
![GitHub Stars](https://img.shields.io/github/stars/isuzu-shiranui/UnityMCP?style=social)

[日本語版](./README.md) | [Tiếng Việt](./README.vi.md)

The Unity Editor itself is the MCP server, with no separate server process to start or manage. MCP clients connect directly to the Streamable HTTP endpoint the Editor publishes at `http://127.0.0.1:<port>/mcp`.

- **No runtime to install**: with no server process, there is no Node, Python, or .NET runtime to set up. The `isuzu-unity-cli` command line is a native binary as well (only installing it with `dotnet tool` needs the .NET 10 SDK).
- **Stays on your machine**: the Editor side sends no telemetry and uses no cloud relay. The CLI makes outbound requests only when `doctor` or `update` checks for a newer version.
- **Every request authenticated**: it binds to `127.0.0.1` only, and every request except `OPTIONS` needs a bearer token. Nothing ships in a player build, Development Build included.
- **MCP and CLI share one path**: the CLI calls the same tools as an MCP client, through the same path. Running a command by hand and calling it from a script are the same too.

Tested with Claude Code, Cursor, Codex, the Gemini CLI, VS Code and Claude Desktop. A tool is a static C# method with `[McpTool]` on it.

If this is your first time, start with [Getting started with Unity MCP](https://unity-mcp.shiranui-isuzu.dev/en/), an illustrated guide that walks through the installation.

## How this differs from a separate-process setup

|  | Unity MCP | A typical separate-process setup |
|---|---|---|
| Server | The Editor itself, no separate process | An MCP server process started and kept running alongside |
| Authentication | Bearer token on every request, `127.0.0.1` only | Depends on the setup |
| Telemetry / cloud | No telemetry and no cloud relay on the Editor side | Some have telemetry on by default, or go through a cloud by default |
| CLI | Same path and same tools as MCP | Often a separate implementation, or none |
| Undoing an edit | One authoring call is one undo step | Varies from tool to tool |
| Checking after a change | One `verify`: recompile, collect errors, read the console (`--test` runs tests too) | You put the steps together yourself |
| Rendering diagnostics | Effective values, GPU statistics, captures compared numerically | Mostly screenshots |
| VRChat | VPM repository (VCC / ALCOM), no Git needed | Often a git URL only |

The right-hand column describes common patterns; individual implementations differ.

## Requirements

- Unity Editor 2022.3 or newer. The EditMode test suite is run on Unity 6000.0.35f1. Unity 7 beta EditMode tests have also been verified on 7000.0.0b1 (Windows)
- A Git client, 2.14.0 or newer, on `PATH`. Unity's Package Manager runs it to fetch a package from a git URL ([Unity manual](https://docs.unity3d.com/Manual/upm-git.html)). The VPM repository below needs none
- `com.unity.nuget.newtonsoft-json` 3.2.1. It is resolved automatically as a dependency

## Installation

In Unity's Package Manager choose **Add package from git URL** and enter:

```
https://github.com/isuzu-shiranui/UnityMCP.git?path=jp.shiranui-isuzu.unity-mcp
```

With the VRChat Creator Companion (VCC) or ALCOM, add the VPM repository `https://unity-mcp.shiranui-isuzu.dev/vpm.json` instead. Both download a package as a zip, so that route needs no Git. The one-click add link, and where to find the button in each app, are on the getting started guide under [If you use VCC or ALCOM](https://unity-mcp.shiranui-isuzu.dev/en/#vpm-title).

Install the CLI. Windows, macOS and Linux are all supported; pick one of these:

**Windows (PowerShell, `install.ps1`)**

```powershell
irm https://raw.githubusercontent.com/isuzu-shiranui/UnityMCP/main/install.ps1 | iex
```

**macOS / Linux (`install.sh`)**

```bash
curl -fsSL https://raw.githubusercontent.com/isuzu-shiranui/UnityMCP/main/install.sh | sh
```

**Windows (winget)**

```powershell
winget install --id IsuzuShiranui.IsuzuUnityCli
```

A new release reaches winget after its manifest passes review in winget-pkgs, so right after a release winget may still install the previous version.

**By hand (Windows / macOS / Linux)**: download the binary for your OS (`win-x64`, `osx-arm64`, `osx-x64` or `linux-x64`) from [GitHub Releases](https://github.com/isuzu-shiranui/UnityMCP/releases) and verify it against the `SHA256SUMS` in the same release.

With the .NET 10 SDK installed, `dotnet tool install -g IsuzuUnityCli` works too.

Then install the skill that teaches the agent the CLI:

```bash
isuzu-unity-cli setup                              # the skill for Claude Code and Codex
isuzu-unity-cli setup --mcp --agent cursor         # clients without skill support register over MCP
```

Claude Code and Codex read the skill and drive the Editor through the CLI, so you don't need to register the MCP server for them. Registering it adds tool definitions to their requests and raises input token usage.

- Codex loads every tool definition it is offered at the start of a session and includes them in every later request. Across six tasks run three times each, the CLI alone completed every task without the MCP server, and input token cost, with cached tokens discounted, fell by 47%. If you do register it, limit it to the `code` group (six tools) with `setup --mcp --agent codex --group code`; even then, it costs about 40% more than the CLI alone.
- Claude Code loads only the tool definitions it needs, so registering the MCP server makes about a 10% difference.

`--agent` accepts `claude-code`, `claude-desktop`, `codex`, `cursor`, `gemini` or `vscode`. Claude Code files the server under the Unity project's path, so start Claude Code in the Unity project folder. Preferences > Unity MCP in the Editor can register a client as well.

Per-client configuration, the Claude Desktop extension bundle and the stdio bridge are in [Connecting MCP clients](docs/en/mcp-clients.md).

### Updating

```bash
isuzu-unity-cli update
```

It brings the CLI, the package in every open Editor and the agents' skill to the newest release together. If you installed the CLI with winget or as a dotnet tool, update it with that tool first, then run `update`. Nothing updates the Claude Desktop extension: when an older one is installed, `update` names the new `isuzu-unity-cli.mcpb` to download, and opening it replaces the old one. Notes for each version are in [Updating](docs/en/updating.md).

## First commands

The server starts when the Editor opens a project, and it publishes a descriptor file. The CLI reads that file, so you never type a port or a token.

```bash
isuzu-unity-cli projects                  # Editors currently running
isuzu-unity-cli tools                     # what this Editor publishes
isuzu-unity-cli call play_mode_status     # invoke a tool
isuzu-unity-cli verify                    # recompile, collect errors, read console errors
```

`verify` gathers the recompile and the error collection that follow a script edit into one call. Add `--test` and it runs the tests as well.

With several Editors open, choose one with `--project <name>`. Inside a project directory the choice is automatic. Every command is described in the [CLI reference](docs/en/cli.md).

## Rendering diagnostics — numbers, not screenshots

Instead of guessing from a screenshot, look a rendering problem up in the values the Editor is actually using, and in numbers.

- **Read the effective values**: `render_pipeline_info` returns the active render pipeline, colour space, graphics API and quality level, and reports a pipeline override set on the quality level. `render_camera_info` returns the view, projection and GPU projection matrices, `shader_info` the pass count, properties, keyword space and render queue, and `material_read` a material's current values, enabled keywords and render queue. `shader_errors` collects shader compilation errors.
- **See what is on the GPU as statistics**: `gpu_readback` reads a buffer or texture back and returns `min`, `max`, `mean`, `zeroCount` and a histogram. `render_capture_buffer` saves depth, normals, motion or opaque as a picture, and for depth also returns the nearest and farthest distance.
- **See what a change did as a difference**: `render_compare` reports how two captures differ as changed pixels, mean and max delta, a bounding box and a grid. `render_capture_ab` captures again with objects hidden and reports the difference.
- **Measure the cost**: `render_stats` returns draw calls, SetPass calls, triangles, vertices, shadow casters and what batching saved, and `render_profile_frame` where a frame's time and memory allocations go. `shader_batching_check` names what stops the SRP Batcher.

Arguments and caveats for each tool are under [Rendering and shaders](docs/en/tools.md#rendering-and-shaders) in the tool reference.

## Tools

The [tool reference](docs/en/tools.md) lists 111 tools. That count includes the conditional ones that appear only when the Timeline, Recorder or Test Framework packages are present.

There are tools for diagnostics (console, `Editor.log`, compile status, tests, scene hierarchy, asset reads), authoring (create and change GameObjects, components, assets, scenes, prefabs and Animator Controllers), rendering, Timeline and Recorder, builds, running a C# snippet, and synthesizing Editor input. An authoring call collapses into a single undo step.

The Timeline tools appear only with `com.unity.timeline`, the Recorder tools only with both `com.unity.recorder` and `com.unity.timeline`, and `test_run` and `test_results` only with `com.unity.test-framework`.

The full list, with the things to know before editing, is in the [tool reference](docs/en/tools.md). Append `?group=diagnostics,authoring` to the MCP URL and `tools/list` returns only those groups. A client receives every tool's description on every request; how much that is appears under [Measured numbers](#measured-numbers) below ([Connecting MCP clients](docs/en/mcp-clients.md)).

## Measured numbers

All of these were measured on 2026-12-18, on the same machine and the same day. Other environments will give other numbers.

| What | Value | Note |
|---|---|---|
| CLI startup (`isuzu-unity-cli --version`) | p50 14.8 ms | Does not connect to the Editor |
| MCP `tools/list` (connection kept open) | p50 0.51 ms | Against the Editor described below |
| Every tool definition `tools/list` returned (112) | 31,994 tokens (about 32,000) | Without `?group=` filtering |
| Tool names only (`isuzu-unity-cli tools` with no arguments) | 357 tokens | |

Conditions:

- Windows 11 Pro / Core i9-14900KF
- isuzu-unity-cli 4.4.2; MCP server (the package embedded in the Editor) 4.4.1
- For `tools/list`, Unity Editor 6000.7.1f1 was already running with a real project open and 3,468 objects in the scene. A second Editor was running at the same time. CLI startup does not need the Editor, but it was measured the same day on the same machine.
- Times are the p50 (median) of 30 runs after 3 warm-up runs.
- Token counts are the API-format JSON counted with tiktoken's `o200k_base`. Another tokenizer gives different counts.
- The 112 is how many tools `tools/list` returned in this environment. It changes with the installed packages and similar factors.

Every tool definition together is about 32,000 tokens, which is not light, and a client receives it on every request. You can cut what you actually pay by appending `?group=` to the MCP URL to keep only the groups you need, or by finding the tool you need in the names-only list (357 tokens) and then reading just that tool's definition with `isuzu-unity-cli tools <name>`.

## Adding a tool

Write one method in the Editor.

```csharp
using System.Linq;
using UnityMCP.Editor.Core;
using UnityMCP.Editor.Core.Attributes;

internal static class MyTools
{
    [McpTool(
        "asset_find_by_type",
        "Find project assets of a given type. Prefer a narrow type and a small limit.",
        Idempotency = McpIdempotency.Safe)]
    public static string[] FindByType(
        [McpArg("type", "Unity type name, e.g. Material.")] string type,
        [McpArg("limit", "Maximum paths to return.")] int limit = 50)
    {
        return UnityEditor.AssetDatabase.FindAssets($"t:{type}")
            .Take(limit)
            .Select(UnityEditor.AssetDatabase.GUIDToAssetPath)
            .ToArray();
    }
}
```

That is all it takes to call it from both MCP clients and the CLI. The JSON Schema comes from the signature. The properties `[McpTool]` accepts are listed in [Architecture](docs/en/architecture.md).

You can also add a tool from a JSON file without writing C#. See [Defined tools](docs/en/defined-tools.md).

## Documentation

- [Tool reference](docs/en/tools.md): every tool, with the things to know before editing
- [Connecting MCP clients](docs/en/mcp-clients.md): per-client configuration, the Claude Desktop bridge, protocol facts
- [CLI reference](docs/en/cli.md): every command, project selection, exit codes, what lands on your machine
- [Defined tools](docs/en/defined-tools.md): `probe`, `script` and `sequence` tools from a JSON file
- [Synthesizing, recording and replaying Editor input](docs/en/input-tools.md): `input_pointer`, `input_key`, `input_record`, `input_replay`
- [Architecture](docs/en/architecture.md): the diagram, Editor-side classes, settings, tests
- [Troubleshooting](docs/en/troubleshooting.md)
- [Security](docs/en/security.md)
- [Code signing policy](docs/en/code-signing-policy.md): how the Windows binary is signed, team roles, privacy
- [Updating](docs/en/updating.md): what to run for each version you might be on
- [Comparison with Unity's official tools](docs/en/benchmark.md): tokens, time and completions when Codex and Claude Code do the same tasks
- [Migrating from v3](docs/en/migration-v3.md)
- [CHANGELOG](jp.shiranui-isuzu.unity-mcp/CHANGELOG.md)

## Security

The server binds to `127.0.0.1` only, and every request except `OPTIONS` needs a bearer token. Treat the descriptor file and the token file as credentials: anything that can read them can run code in the Editor. Nothing ships in a player build, Development Build included. Details are in [Security](docs/en/security.md).

## License

MIT
