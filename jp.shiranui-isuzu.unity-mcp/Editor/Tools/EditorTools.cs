using Newtonsoft.Json.Linq;

using UnityMCP.Editor.Core;
using UnityMCP.Editor.Core.Attributes;
using UnityMCP.Editor.Handlers;
using UnityMCP.Editor.Resources;

namespace UnityMCP.Editor.Tools
{
    /// <summary>
    /// Screenshots, arbitrary code execution, menu items, and project metadata.
    /// </summary>
    internal static class EditorTools
    {
        private static readonly MenuItemCommandHandler MenuHandler = new();
        private static readonly AssembliesResourceHandler Assemblies = new();
        private static readonly PackagesResourceHandler Packages = new();

        [McpTool(
            "capture_screenshot",
            "Capture the Game or Scene view, or an Editor panel, as an image. " +
            "Every view whose name ends in _window, and inspector, hierarchy, project and console, is read " +
            "off the screen and is Windows-only; game and scene render through the camera and work " +
            "everywhere. The capture waits while a shader variant is compiling, and is taken again when " +
            "rendering it started a compile, because a variant still compiling draws as a cyan " +
            "placeholder. A screen-read view returns whatever is drawn in that rectangle, so the call " +
            "is refused when another application is in front of the Editor. It also focuses the " +
            "window first, which raises a docked tab over whatever the person at the Editor was " +
            "looking at. An MCP client receives the picture as an image; the CLI writes it to " +
            "a file and prints the path, because the same picture read out of a terminal as " +
            "base64 costs over a hundred times what it does as an image. Even as an image it " +
            "costs more than all but a few replies here, about 800 tokens at the default size, " +
            "so lower 'max_size' when the question is about layout rather than detail, and " +
            "read the numbers with " +
            "inspect_read or reflect_read when a number would answer it. Name the object the " +
            "picture is about in 'focus' so a camera pointed somewhere else is refused rather " +
            "than paid for. A 'game' or 'scene' capture renders the camera at the size asked for, " +
            "and a size of another shape than the view is another frustum: culling, level of " +
            "detail and anything the pipeline keeps per camera come out differently from what the " +
            "view shows, so repeated captures at such a size are not comparable to it. Use " +
            "render_at 'view' when the picture is evidence about the frame rather than a " +
            "thumbnail.",
            Idempotency = McpIdempotency.Unsafe)]
        public static JObject CaptureScreenshot(
            [McpArg("view", "What to capture. 'game' and 'scene' render through the camera. " +
                            "'game_view_window' and 'scene_view_window' grab those windows off the " +
                            "screen instead, which is the only way to get gizmos, overlays and the " +
                            "toolbar. 'inspector', 'hierarchy', 'project', 'console' and " +
                            "'window:<title>' are grabbed the same way.")]
            string view = "game",
            [McpArg("max_size", "Longest edge of the returned image, in pixels.")]
            int maxSize = 1024,
            [McpArg("width", "Exact capture width; overrides max_size.")]
            int? width = null,
            [McpArg("height", "Exact capture height; overrides max_size.")]
            int? height = null,
            [McpArg("save_path", "Write the PNG here and return the path instead of the image. " +
                                 "Use this when the picture is going to render_compare rather than " +
                                 "to a human. Any missing directories are created, and an existing " +
                                 "file at this path is overwritten.")]
            string savePath = null,
            [McpArg("camera", "Scene path of the camera to render 'game' through. Omit to use " +
                              "Camera.main, which is not necessarily the one you just made.")]
            string camera = null,
            [McpArg("warmup_frames", "Editor frames to render the camera through before the " +
                                     "capture, 0 to 300. Temporal anti-aliasing, auto exposure " +
                                     "and other effects that converge over frames need these after " +
                                     "a change or a domain reload; in edit mode nothing else renders " +
                                     "the camera, so waiting alone does not converge them. Each " +
                                     "frame renders at the size of the capture. Time.frameCount " +
                                     "does not advance in edit mode, so an effect keyed on the " +
                                     "frame number converges only in play mode.")]
            int warmupFrames = 0,
            [McpArg("render_at", "'capture' renders at the size asked for. 'view' renders at the " +
                                 "size of the view the camera normally draws into and scales only " +
                                 "the picture, so the frame is the one the view shows. 'game' and " +
                                 "'scene' only.")]
            string renderAt = "capture",
            [McpArg("focus", "Scene path of the object the picture is supposed to show. The call " +
                             "is refused when that object is outside what the camera sees, instead " +
                             "of returning a valid picture of somewhere else; otherwise the reply " +
                             "says where in the frame it landed, as fractions from 0 to 1. Takes " +
                             "the 'game' and 'scene' views only: a panel view is captured from the " +
                             "window rather than rendered through a camera.")]
            string focus = null,
            [McpArg("position", "World position to render from, as {x, y, z}. The camera is put back " +
                                "after every render, so the scene keeps its own framing. This and " +
                                "the three below apply to 'game' and 'scene' only.")]
            JObject position = null,
            [McpArg("look_at", "World point to aim at, as {x, y, z}. Not together with rotation.")]
            JObject lookAt = null,
            [McpArg("rotation", "World rotation in degrees, as {x, y, z}.")]
            JObject rotation = null,
            [McpArg("fov", "Vertical field of view in degrees, for a perspective camera.")]
            float? fov = null)
        {
            var request = ToolArgs.Of(
                ("view", view),
                ("maxSize", maxSize),
                ("width", width),
                ("height", height),
                ("savePath", savePath),
                ("camera", camera),
                ("focus", focus),
                ("renderAt", renderAt),
                ("position", position),
                ("lookAt", lookAt),
                ("rotation", rotation),
                ("fov", fov));

            var pose = ScreenshotCapture.CameraPose.Read(request, view);

            if (warmupFrames < 0 || warmupFrames > ScreenshotCapture.MaxWarmupFrames)
            {
                throw new McpToolException(
                    "invalid_params",
                    $"'warmup_frames' takes 0 to {ScreenshotCapture.MaxWarmupFrames}; {warmupFrames} is outside that.");
            }

            if (warmupFrames > 0)
            {
                ScreenshotCapture.CameraShot? shot = null;

                // Resolved now so a missing camera or an unusable size is refused in this reply,
                // not after the frames have been spent.
                if (view == "game" || view == "scene")
                {
                    shot = ScreenshotCapture.ResolveShot(
                        view, maxSize, width, height, camera,
                        ScreenshotCapture.RendersAtView(request), out var refusal);

                    if (shot == null)
                    {
                        return new JObject { ["error"] = refusal };
                    }

                    pose.RefuseIfUnusable(shot.Value.Camera);
                    shot = shot.Value.From(pose);
                }

                return new DeferredToolResult(FrameSequencer.Run(
                    ScreenshotCapture.CaptureWarmed(request, shot, warmupFrames), "capture_screenshot"));
            }

            if (!UnityEditor.ShaderUtil.anythingCompiling)
            {
                var shot = ScreenshotCapture.Capture(request);

                if (!UnityEditor.ShaderUtil.anythingCompiling)
                {
                    return shot;
                }
            }

            return new DeferredToolResult(FrameSequencer.Run(ScreenshotCapture.CaptureCompiled(request), "capture_screenshot"));
        }

        [McpTool(
            "execute_code",
            "Compile and run a C# snippet inside the Editor and return its value. The snippet is " +
            "placed in a method body, so use `return <expr>;` to surface a result; a using directive " +
            "is a compile error there. System, System.Collections, System.Collections.Generic, " +
            "System.Linq, System.Reflection, System.Threading.Tasks, UnityEngine and UnityEditor are already " +
            "imported, so write only other types in full. Private and internal members can be called " +
            "like public ones. Full Editor API access, " +
            "including destructive operations, so read before you write. " +
            "Identical snippets are compiled once and reused; pass changing values through args " +
            "(read as args[\"name\"]) so the snippet stays the same. Top-level await works: " +
            "`await McpSnippet.Frames(n)` lets the Editor update n times (it does not wait for " +
            "rendering to settle) and `await McpSnippet.Until(() => condition, seconds)` waits for a condition.",
            Idempotency = McpIdempotency.Unsafe)]
        public static JObject ExecuteCode(
            [McpArg("code", "C# statements to run. Use `return <expr>;` to return a value.")]
            string code = null,
            [McpArg("code_base64",
                "The same snippet, base64-encoded; takes precedence over `code`. Plain `code` is " +
                "fine when a real JSON encoder builds the request. Use this instead when the " +
                "request is assembled by hand — a shell heredoc, string concatenation — because " +
                "backslashes and newlines in C# string literals are then easy to mangle, and the " +
                "result is a compile error in generated source the caller never sees.")]
            string codeBase64 = null,
            [McpArg("args", "Values for the snippet, read inside it as args[\"name\"] (a Newtonsoft JObject).")]
            JObject args = null)
        {
            if (string.IsNullOrEmpty(code) && string.IsNullOrEmpty(codeBase64))
            {
                throw new McpToolException("invalid_params", "Pass either 'code' or 'code_base64'.");
            }

            var parameters = ToolArgs.Of(
                ("code", code),
                ("code_base64", codeBase64));

            if (args == null)
            {
                return CodeExecutor.Execute(parameters);
            }

            return CodeExecutor.Execute(CodeExecutor.ReadSnippet(parameters), args);
        }

        [McpTool(
            "menu_execute",
            "Invoke an Editor menu item by its full path, e.g. 'Assets/Refresh'. " +
            "Menu items can do anything the menu can, including irreversible operations. " +
            "Success means the item was found and invoked, not that what it started has " +
            "finished: an item that opens a dialog or leaves a rename field waiting reports " +
            "success while the work is still pending, so check for the result rather than " +
            "trusting the reply. Prefer a named tool where one exists — material_create, " +
            "animator_create and animation_clip_create all cover Assets/Create items that need " +
            "the rename field dismissed before the asset exists.",
            Idempotency = McpIdempotency.Unsafe)]
        public static JObject MenuExecute(
            [McpArg("menu_item", "Full menu path, e.g. 'Window/General/Console'.")]
            string menuItem)
        {
            return MenuHandler.Execute("execute", ToolArgs.Of(("menuItem", menuItem)));
        }

        [McpTool(
            "project_assemblies",
            "List the assemblies loaded in the Editor. Use this to find the assembly a type lives " +
            "in before referencing it from execute_code.",
            Idempotency = McpIdempotency.Safe)]
        public static JObject ProjectAssemblies(
            [McpArg("include_system_assemblies", "Include System.* and framework assemblies.")]
            bool includeSystemAssemblies = false,
            [McpArg("include_unity_assemblies", "Include Unity's own assemblies.")]
            bool includeUnityAssemblies = true,
            [McpArg("include_project_assemblies", "Include assemblies built from this project.")]
            bool includeProjectAssemblies = true,
            [McpArg("limit", "Maximum entries to return.")]
            int? limit = null,
            [McpArg("offset", "Entries to skip, for paging.")]
            int offset = 0,
            [McpArg("fields", "Comma-separated field whitelist, to keep responses small.")]
            string fields = null)
        {
            return Assemblies.FetchResource(ToolArgs.Of(
                ("includeSystemAssemblies", includeSystemAssemblies),
                ("includeUnityAssemblies", includeUnityAssemblies),
                ("includeProjectAssemblies", includeProjectAssemblies),
                ("limit", limit),
                ("offset", offset),
                ("fields", fields)));
        }

        [McpTool(
            "project_packages",
            "List the UPM packages this project depends on, with their resolved versions.",
            Idempotency = McpIdempotency.Safe)]
        public static JObject ProjectPackages(
            [McpArg("include_registry", "Include registry metadata for each package.")]
            bool includeRegistry = false,
            [McpArg("limit", "Maximum entries to return.")]
            int? limit = null,
            [McpArg("offset", "Entries to skip, for paging.")]
            int offset = 0,
            [McpArg("fields", "Comma-separated field whitelist, to keep responses small.")]
            string fields = null)
        {
            return Packages.FetchResource(ToolArgs.Of(
                ("includeRegistry", includeRegistry),
                ("limit", limit),
                ("offset", offset),
                ("fields", fields)));
        }
    }
}
