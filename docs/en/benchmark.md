# UnityMCP vs. Unity's Official Tools (2026-12-21)

[Back to the README](../../README.en.md)

We compared the UnityMCP 4.5.0 release candidate against the latest releases of Unity's official CLI and package on the same project and tasks. Each tool was configured as recommended by its own documentation: CLI and agent skills only, with no MCP server registered.

## Summary

| | UnityMCP | Unity official |
|---|---:|---:|
| Codex input tokens (effective, 32 general-task runs) | 312,590 | 1,827,334 (5.8×) |
| Claude Code input tokens (effective, 32 general-task runs) | 545,993 | 953,972 (1.7×) |
| Codex input tokens (effective, 20 bug-fix runs) | 263,717 | 1,083,963 (4.1×) |
| Claude Code input tokens (effective, 20 bug-fix runs) | 369,040 | 496,969 (1.3×) |
| Codex time (32 general-task runs) | 644 s | 1,971 s (3.1×) |
| Claude Code time (32 general-task runs) | 387 s | 671 s (1.7×) |
| Runs completed (general tasks, Codex / Claude Code) | 32 / 32 | 32 / 27 |
| Runs completed (bug fixes, Codex / Claude Code) | 20 / 19 | 19 / 20 |
| Running a new C# snippet (CLI startup included) | 44 ms | 129 ms |
| Running the same C# snippet again (CLI startup included) | 22 ms | 129 ms |

Effective tokens = uncached input + 0.1 × cached input. Multipliers in parentheses are relative to UnityMCP.

- UnityMCP used fewer effective tokens across every suite—Unity's official tools used 4.1–5.8× as many with Codex and 1.3–1.7× as many with Claude Code.
- In C# execution, UnityMCP was roughly 3× faster on new code and 6× faster on repeated runs of the same code.

## Setup compared

| | UnityMCP | Unity official |
|---|---|---|
| Version | 4.5.0 release candidate (package and CLI) | Unity CLI 1.4.0, `com.unity.pipeline` 1.2.0 (released 2026-12-18), `unity-agent-plugin` 0.1.12-beta |
| Agent setup | `isuzu-unity-cli setup` (1 skill) | Files installed by `unity setup codex` / `unity setup claude`: the plugin's `using-unity` skill, 37 skills added by `unity skill install`, and (for Claude Code) a session-start hook |
| MCP server | Not registered (as recommended in the README) | Not registered (`unity setup` does not register one) |
| How the agent drives the Editor | `isuzu-unity-cli call <tool>` | `unity command <group> <name>` |

By default, `unity setup` installs the plugin and skills into the user-level configuration. For this benchmark, the same files were placed in the test project only (`.agents/skills` for Codex; `.claude/skills` and the hook in `.claude/settings.json` for Claude Code).

## Method

- Project: Two identical copies of the same fixture project on Unity 6000.5.10f1, differing only in the installed integration package.
- Tasks: Two task suites:
  - 16 general tasks (G1–G16): G1–G10 cover everyday Editor workflows; G11–G16 run C# inside the Editor.
  - 10 bug fixes (B1–B10): the agent is given only the symptom and must diagnose and fix the cause.
- Evaluation: Each task ran twice with identical seeds and was graded by automated checks in the fixture project. For bug fixes, the checks call the fixed code with inputs not mentioned in the prompt to verify that it behaves correctly.
- Compilation before grading: Before grading a bug fix, the harness triggered script compilation in the Editor, so results reflect the state a developer would see upon returning to Unity.
- Commit difference: The general tasks were measured on an earlier commit of the 4.5.0 release candidate; the bug fixes were measured on a later commit that added the scene-save fix, a stop condition for `play_mode_step` and more error hints.
- Agents and environment: Codex ran `gpt-6-astra` (low reasoning effort, `codex-cli` 0.177.3); Claude Code ran Sonnet 5.5 (`2.1.353`). Both ran in a clean environment with no user settings, skills, or MCP servers loaded.
- C# timing: Median wall-clock time across 20 runs of the same snippet through each CLI, including CLI process startup (since that is what an agent waits on). The Editor was kept in the background.
- Token counting: Tool-definition and skill tokens were measured with Anthropic's `count_tokens`; CLI response tokens were counted with `tiktoken`'s `o200k_base` encoding.

## General tasks (G1–G16)

| | Codex / UnityMCP | Codex / official | Claude Code / UnityMCP | Claude Code / official |
|---|---:|---:|---:|---:|
| Completed | 32/32 | 32/32 | 32/32 | 27/32 |
| Input (total) | 1,437,572 | 9,805,329 | 3,085,639 | 5,499,198 |
| Uncached input | 187,592 | 940,890 | 263,810 | 448,947 |
| Effective | 312,590 | 1,827,334 | 545,993 | 953,972 |
| Output | 11,597 | 34,390 | 2,214 | 3,177 |
| Model requests | 118 | 336 | 108 | 158 |
| Time | 644 s | 1,971 s | 387 s | 671 s |

Effective tokens per task (mean of two runs). For tasks with incomplete runs, the completion count is shown in parentheses.

| Task | Codex / UnityMCP | Codex / official | Claude Code / UnityMCP | Claude Code / official |
|---|---:|---:|---:|---:|
| G1 The camera does not show its target | 12.8k | 67.6k | 20.7k | 24.2k (0/2) |
| G2 Compile error | 10.9k | 57.4k | 16.2k | 30.9k |
| G3 Find the script that throws | 11.9k | 41.0k | 13.9k | 22.2k |
| G4 Build a grid | 8.0k | 79.6k | 20.0k | 29.4k |
| G5 Change a prefab's default | 7.6k | 58.5k | 17.0k | 21.5k (0/2) |
| G6 Find AudioSources with Play On Awake | 8.6k | 59.1k | 13.3k | 27.2k |
| G7 Add a script and attach it | 8.6k | 62.5k | 17.4k | 41.5k |
| G8 Report the failing tests | 13.3k | 43.6k | 17.1k | 30.8k |
| G9 Read a value in Play mode | 7.9k | 68.2k | 13.1k | 37.3k |
| G10 Press a UI button | 7.7k | 112.6k | 13.1k | 41.0k (1/2) |
| G11 Read the camera's render after a change | 14.0k | 60.8k | 17.9k | 29.4k |
| G12 Read and write private state | 11.5k | 40.4k | 17.1k | 28.8k |
| G13 Report a material's keywords | 7.6k | 28.0k | 21.1k | 29.2k |
| G14 Run a long job | 11.4k | 46.5k | 21.4k | 34.3k |
| G15 Read a value from a prefab | 7.2k | 39.6k | 12.9k | 20.1k |
| G16 Find a light in another scene | 7.2k | 48.4k | 20.7k | 29.2k |

UnityMCP used fewer effective tokens on all 16 tasks with both Codex and Claude Code.

## Bug fixes (B1–B10)

| | Codex / UnityMCP | Codex / official | Claude Code / UnityMCP | Claude Code / official |
|---|---:|---:|---:|---:|
| Completed | 20/20 | 19/20 | 19/20 | 20/20 |
| Effective | 263,717 | 1,083,963 | 369,040 | 496,969 |
| Time per run (median) | 40 s | 66 s | 12 s | 12 s |

| Task | Symptom |
|---|---|
| B1 | One press of the buy button takes the money twice |
| B2 | Every pause makes the score for a kill grow larger |
| B3 | An enemy at 0 HP comes back to life and keeps moving |
| B4 | The prefab's colour was changed, but some instances keep the old one |
| B5 | Landing during a dash stops all later jumps |
| B6 | The attack animation does not return to Idle |
| B7 | The timer runs at a different speed at different frame rates |
| B8 | Pressing the button does not change the score display |
| B9 | On Hard, enemies have the same HP as on Normal |
| B10 | A crate falls through the floor |

Duration is compared by median rather than total. In two Codex / UnityMCP runs, the model took over five minutes to produce its final response after all Unity work had already finished, which would otherwise dominate the total.

## Incomplete runs

- Official / Claude Code (5 general-task runs): In both G1 and both G5 runs, the agent edited the scene or prefab YAML files directly instead of using Unity commands. Because the open Editor did not see those changes, the runs failed. One G10 run finished without pressing the button.
- Official / Codex (1 bug-fix run, B4): The scene was left with unsaved changes.
- UnityMCP / Claude Code (1 bug-fix run, B4): The agent inspected the affected instances and stopped without fixing them or saving the scene.

None of these were harness errors; they reflect how the agent behaved under each setup and are recorded as-is.

## Where the difference comes from

- Per-request skill overhead: Codex and Claude Code include the name and description of every installed skill in every request—126 tokens for UnityMCP's single skill vs. 4,344 tokens for the 38 official skills.
- Skill content loaded into context: The official setup routes the agent from `using-unity` (5,174 tokens) to `unity-cli` (7,335 tokens) or `unity-pipeline` (6,507 tokens). UnityMCP's single skill is 3,896 tokens in total.
- Extra round trips: Across the general tasks, Codex made 118 model requests with UnityMCP compared to 336 with the official tools. In all 32 official Codex runs, the first two requests were spent reading the skill files referenced by `using-unity` before any task work began.

## Running C#

| | UnityMCP `call execute_code` | Official `command script eval` |
|---|---:|---:|
| Repeated code | 21.7 ms | 128.7 ms |
| New, short snippet | 44.0 ms | 129.4 ms |
| New, slightly longer snippet | 49.2 ms | 141.8 ms |

All timings include CLI process startup.

- UnityMCP caches compiled results for previously seen code, making repeated runs faster.
- The official CLI took roughly the same time for new and repeated code. Most of the latency is in the CLI-to-Editor round trip rather than compilation.

Response size (`o200k_base` tokens):

| Case | UnityMCP | Official | Official `--result-only` |
|---|---:|---:|---:|
| Returning a number | 6 | 2 | 2 |
| Non-existent member (`Mathf.Abss`) | 48 (includes similar member signatures as hints) | 44 | 106 |
| Five lines, each with a compile error | 69 (truncated to 3) | 145 (all 5) | 211 |
| Accessing a private member | 63 (includes reflection hint) | 47 | 109 |

- On a successful run, the official CLI has the most compact output—just the bare value—whereas UnityMCP returns JSON (`{"returnValue":42}`).
- For a private member, the official CLI only reports that it does not exist. Separately, its `--internals` flag lets snippets call Unity's internal module APIs directly, whereas UnityMCP 4.5.0, the version measured, cannot call them directly and instead returns a hint showing how to call them through reflection.
- The official `--auto-import` flag automatically adds missing namespaces and recompiles. UnityMCP instead suggests the fully qualified type name when there is a single unambiguous match.

## Tool-definition overhead (if MCP is registered)

Neither setup recommends registering an MCP server. If you do register one, the client incurs the following tool-definition overhead on every request:

| | Tools | Tokens |
|---|---:|---:|
| UnityMCP | 111 | 46,201 |
| Unity official `unity mcp` | 193 | 51,798 |

Both servers let you filter the exposed tools: UnityMCP accepts a `?group=` query parameter on the URL (for example, `?group=code` exposes 6 tools / 2,068 tokens), while the official server provides `--tools`, `--exclude-tool-groups`, and `--tool-groups` (exposing one tool per group).

## Caveats

- As instructed by its skills, the official setup saves scripts under `AgentScripts/` for reuse. Because that directory sits outside `Assets/`, the between-task reset did not clear it, so later tasks may have reused scripts written during earlier ones. This reuse is by design and would only favour the official tools.
- The official agent plugin is still in beta (`0.1.12-beta`), whereas `com.unity.pipeline` `1.2.0` is a full release.
- All runs were executed on a single machine with two runs per task, so small per-task differences fall within run-to-run noise. However, the overall gap on general tasks (5.8× with Codex, 1.7× with Claude Code) held in the same direction across every individual task.
