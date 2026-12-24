---
name: isuzu-unity-cli
description: >
  Drive the open Unity Editor from the shell with the isuzu-unity-cli command: console errors,
  compiling and tests, scenes, GameObjects and components, prefabs, play mode, uGUI clicks, and C#
  run inside the Editor. SKILL.md gives a command for each common task, so no tool list is needed.
---

# isuzu-unity-cli

Each command talks to the Unity Editor that has this project open and prints compact JSON. A call
returns when its work is done: `play_mode_play` returns once play mode has started, and a call that
takes long waits for its result.

## Rules

- Do not list tools. The table below covers common work; for anything else run
  `isuzu-unity-cli tools --search <words>`, then `isuzu-unity-cli tools <name>`.
- Put every call you already know into one shell command with the template for your shell below. Do not read
  again to confirm a change: each reply already shows the result, and you can answer from it.
- Windows PowerShell deletes double quotes inside arguments, so never pass JSON text. Use
  `--name value`; repeat an option for a list (`--paths a --paths b`); `--values.m_Mass 2` sets one
  field of an object argument; a vector is `--position '1,0,2'`; anything else goes in a file:
  `--args-file args.json`.
- Do not reach for Python or jq: they may not be installed, and `--bare`, `render_sheet` and
  `render_compare` cover reading a reply and working with captures.
- Single-quote values with spaces, commas or `@`: `'/Main Camera'`, `'error,warning'`,
  `'@scene:/Boss/Enemy/health'`. Unquoted, PowerShell splits `1,0,2` into three words.
- Scene paths start with `/`. Siblings that share a name take a 0-based index: `/Audio/Speaker[1]`.
- Property paths are serialized names (`m_Mass`, `m_LocalPosition.x`, a script's field name); the C#
  name (`mass`) also works when it is unambiguous, and a miss lists the nearest names.

## Template

Bash, Git Bash included:

```bash
( set -o pipefail
  u() { MSYS_NO_PATHCONV=1 isuzu-unity-cli "$@" || exit; }
  trap 'isuzu-unity-cli call play_mode_stop' EXIT
  u call play_mode_play
  u call ui_click --text Start )
```

PowerShell:

```powershell
$OutputEncoding = [Text.UTF8Encoding]::new($false)
function u { $input | isuzu-unity-cli @args; if ($LASTEXITCODE) { throw "isuzu-unity-cli $args failed ($LASTEXITCODE)" } }
try {
  u call play_mode_play
  u call ui_click --text Start
} finally { isuzu-unity-cli call play_mode_stop }
```

A failed call ends the command, so the calls after it do not run on a broken state, and `trap` or
`finally` leaves play mode. Without play mode, neither is needed. In Bash, `set -e` may have no
effect in an agent's shell, and `exit` inside a pipe or `$( )` ends only that part, so add `|| exit`
after those: `r=$(u call ...) || exit`, then `head -c 2000 <<<"$r"` to cut a long reply.
`MSYS_NO_PATHCONV` stops Git Bash from turning `/Main Camera` into a Windows path; it also leaves
`/c/...` alone, so write file paths as `C:/...`.
`$OutputEncoding` keeps non-ASCII text intact when a snippet is piped in; Windows PowerShell 5.1
sends `?` in its place otherwise.

## Tasks

| Task | Calls |
|---|---|
| Fix compile errors | `u verify` prints each error with the source lines around it; after the edit, `u verify --test --filter <regex>` compiles and runs the tests in one call |
| Run tests | `u verify --no-compile --test --filter <regex>` (EditMode; `tests: none matched` when nothing matched) |
| Console errors and warnings | `u call console_read_logs --type 'error,warning' --limit 30` |
| Find objects | `u call scene_browse_hierarchy --name <text>` or `--component <Type>` |
| Objects matching a condition | `execute_code` with `McpSnippet.All<T>(true)` and `McpSnippet.PathOf` (below) |
| Every property of an object | `u call inspect_list --object_path <path> --detail full` |
| Read or write a property | `u call inspect_read --object_path <path> --property_path <prop>`; `inspect_write` also takes `--value <v>`, or `--values.<prop> <v>` for several. The component is found from the property; add `--component_type <Type>` when several have it |
| Change a prefab asset | `u call inspect_write --asset_path Assets/X.prefab --property_path <prop> --value <v>` saves it; `overriddenBy` lists scene instances that keep their own value; `--object_path Child/Name` for a child |
| Create an object | `u call gameobject_create --name <n> --parent_path <path> --position '1,0,2'` |
| Add a component | `u call gameobject_add_component --object_path <path> --component_type <Type> --values.<field> <v>` |
| Many objects by a formula | `foreach ($i in 0..9) { u call gameobject_create --name "Item$i" --parent_path /Root --position "$($i * 2),0,0"; u call gameobject_add_component --object_path "/Root/Item$i" --component_type Rigidbody --values.m_Mass ($i + 1) }`, then `u call scene_save` |
| Add a script, then use it | one command: write the file, `u verify`, `u call gameobject_add_component --object_path /<name> --component_type <Class> --values.<field> <v>`, `u call scene_save`. A name without a leading `/` is looked up anywhere in the scene |
| Why a camera does not draw an object | the second snippet below gives every usual cause in one call; fix the one it shows with `inspect_write`, then `u call scene_save` |
| Exception in play mode | `u call play_mode_play`, `u call play_mode_step --count 150`, `u call console_read_logs --type error --stack_trace true --limit 5` |
| A value while playing, or its value after each call that changes it | `u call play_mode_play --paused`, then `u call play_mode_step --seconds 3 --changes --paths '@scene:/<object>/<Component>/<field>'`: `changes` lists `[frame, time, value]` each time the value changed, which is its value right after the code that changed it. No breakpoints or source reading needed. `--until '<C# bool>'` in place of `--seconds` stops at the first frame it is true |
| Press a uGUI button | `u call ui_click --text <label>` (or `--object_path`): `textChanges` shows the text it changed |
| Open a scene | `u call scene_open --path Assets/Scenes/Main.unity`: refuses over unsaved changes instead of losing them |
| Save the scene | `u call scene_save` |
| Picture from a chosen viewpoint | `u call capture_screenshot --position '0,2,-8' --look_at '0,1,0' --fov 40 --warmup_frames 48 --save_path <file.png>`: the camera itself stays where it is |
| Look at several pictures, or a part of them | `u call render_sheet --paths a.png --paths b.png --crop.x 0.4 --crop.y 0.3 --crop.width 0.2 --crop.height 0.2 --save_path <sheet.png>`; `render_compare --before a.png --after b.png` gives the difference in numbers |
| Change something, let the Editor render, then read the result | one `execute_code` with `await McpSnippet.Frames(8);` between the change and the read |
| Work that finishes over several Editor updates | one `execute_code`: start it, `await McpSnippet.Until(() => <done>, <seconds>);`, return the result |

## execute_code

`--bare` prints only the returned value, a string without quotes, so nothing has to
take it out of the JSON; log output goes to stderr. Pipe a snippet you run once with `--file -`. Save one you will run again with other values to a
file, pass the values with `--args.<name> <value>` (read as `args["name"]`), and run it again with
`--file <path>`: the command stays short and the snippet compiles once.

```powershell
@'
return McpSnippet.All<Light>(true)
    .Where(l => l.enabled && l.gameObject.activeInHierarchy)
    .Select(l => McpSnippet.PathOf(l.gameObject));
'@ | u call execute_code --file -
```

```bash
isuzu-unity-cli call execute_code --bare --file - <<'EOF'
return McpSnippet.All<Light>(true).Select(l => McpSnippet.PathOf(l.gameObject));
EOF
```

One snippet does what a shell loop of calls would: find, change and check in one call, and return
only what is wrong, such as `new { total = items.Length, failed = bad.Length, examples = bad.Take(5) }`.
A `total` of 0 tells you the search found nothing.

Why a camera does not draw an object (replace the two paths):

```powershell
@'
var cam = McpSnippet.Find("/Main Camera").GetComponent<Camera>();
var r = McpSnippet.Find("/Path/To/Object").GetComponentInChildren<Renderer>(true);
return new { cameraObjectActive = cam.gameObject.activeInHierarchy, cameraEnabled = cam.enabled, cam.targetTexture, cam.cullingMask, r.gameObject.layer, layerInMask = (cam.cullingMask & (1 << r.gameObject.layer)) != 0,
    objectActive = r.gameObject.activeInHierarchy, rendererEnabled = r.enabled, material = r.sharedMaterial ? r.sharedMaterial.name : null,
    cam.nearClipPlane, cam.farClipPlane, depth = cam.transform.InverseTransformPoint(r.bounds.center).z, halfDepth = r.bounds.extents.z,
    inFrustum = GeometryUtility.TestPlanesAABB(GeometryUtility.CalculateFrustumPlanes(cam), r.bounds) };
'@ | u call execute_code --file -
```

- Statements with `return <value>`. `System`, `System.Linq`, `UnityEngine`, `UnityEditor` and both
  `SceneManagement` namespaces are imported. `McpSnippet` has `PathOf(go)`, `Find(path)`,
  `IdOf(obj)` and `All<T>(includeInactive)`.
- Record scene edits with `Undo.RegisterCreatedObjectUndo` or `Undo.RecordObject`, then save in the
  snippet or with `u call scene_save`. `unsavedScenes` in a reply names a scene saved but changed since.
- A compile error names the line and column in your snippet.
- `await` works at the top level. `McpSnippet.Frames(n)` lets the Editor update n times and
  `McpSnippet.Until(condition, seconds)` waits for a condition, so no sleep loop between calls is needed.
- Private and internal members are called like public ones: `UnityEditor.VFX.VFXGraph` needs no
  reflection. Only in snippets; the same line in a project script does not compile.

## Waiting for Unity

| Waiting for | Do this |
|---|---|
| A job (an id from MCP, or exit code 4 here) | `isuzu-unity-cli jobs <id> --wait` in a background shell; it ends when the job does |
| A project that is not open yet | `isuzu-unity-cli open <folder>`: starts the Unity version the project names, or finds the Editor that already has it open, and returns when it is ready. Unity's own arguments go after `--` |
| A project to work in without a window | `isuzu-unity-cli open <folder> --headless`: `--view game` captures work (`--position`, `--look_at`), the Scene view and panels do not exist |
| Unity to close | `isuzu-unity-cli close <folder>`: refuses over unsaved changes. Close every Editor you opened headless when you are done, and no Editor you did not open |
| Unity to open, or to finish reloading | `isuzu-unity-cli wait` (add `--timeout 600` for a first import) |
| Scripts to compile | `u verify` |
| Files edited outside Unity | `u call asset_refresh`: imports what changed, and when a script changed also waits for the compile and fails if it does not compile. `asset_reimport --path <path>` forces one that did not change |
| Package Manager after a manifest change | No command waits for it: `package_resolve` answers before the resolve and the domain reload that follow. Say what you are waiting for and let the user tell you |

Do not write a wait loop of your own. A request sent to the Editor's port by hand is refused
without its token, `health` always has a `dialog` key (null when there is none), and the shared
Editor.log belongs to whichever Editor started last.

## When a call fails

| Output | Meaning |
|---|---|
| `error [not_found]` | The path or name does not exist; the message lists what does |
| `error [invalid_params]` | A wrong argument; `isuzu-unity-cli tools <name>` shows the right ones |
| `error [conflict]` | Several matches, or something covers the element you tried to click; the message names them |
| `error [play_refused]` | Play mode did not start; `u verify` shows the compile errors |
| exit code 4 | The wait ran out while the work continues; the message says how to pick it up |
| exit code 5, `error [awaiting_dialog]` | A dialog needs an answer and waiting again never ends: `u call editor_dialog_list`, then `editor_dialog_press` |
| exit code 6, `error [editor_busy]` | Compiling, importing, or inside another call; wait again |
| `No running Unity Editor found` | Open the project in Unity first |

More: `reference/tools.md` (tools by area), `reference/workflows.md` (dialogs, a stuck Editor,
input recording).
