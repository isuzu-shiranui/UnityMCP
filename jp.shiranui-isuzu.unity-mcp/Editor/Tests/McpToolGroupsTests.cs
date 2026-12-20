using System.Linq;

using Newtonsoft.Json.Linq;

using NUnit.Framework;

using UnityMCP.Editor.Core;
using UnityMCP.Editor.Core.Attributes;

namespace UnityMCP.Editor.Tests
{
    /// <summary>
    /// Every tool lands in exactly one group, the attribute can override it, and a client can
    /// ask for a subset without seeing the rest.
    /// </summary>
    [TestFixture]
    internal sealed class McpToolGroupsTests
    {
        private static class Tools
        {
            [McpTool("console_read_logs_x", "Reads.", Idempotency = McpIdempotency.Safe, MainThread = false)]
            public static int Read() => 1;

            [McpTool("gameobject_create_x", "Creates.")]
            public static int Create() => 2;

            [McpTool("render_compare_x", "Compares.", Idempotency = McpIdempotency.Safe)]
            public static int Compare() => 3;

            [McpTool("odd_name", "Overridden into timeline.", Group = McpToolGroups.Timeline)]
            public static int Odd() => 4;
        }

        private static class BadGroup
        {
            [McpTool("bad_group", "Names a group that does not exist.", Group = "misc")]
            public static int Bad() => 0;
        }

        private static class UndoOffThread
        {
            [McpTool("undo_off_thread", "Undo cannot run off the main thread.", MainThread = false, UndoGroup = "x")]
            public static int Bad() => 0;
        }

        [Test]
        public void GroupsDeriveFromThePrefixAndTheAttributeOverrides()
        {
            var catalog = ToolCatalog.BuildFromTypes(new[] { typeof(Tools) });

            Assert.That(catalog.Errors, Is.Empty);
            Assert.That(Group(catalog, "console_read_logs_x"), Is.EqualTo(McpToolGroups.Diagnostics));
            Assert.That(Group(catalog, "gameobject_create_x"), Is.EqualTo(McpToolGroups.Authoring));
            Assert.That(Group(catalog, "render_compare_x"), Is.EqualTo(McpToolGroups.Rendering));
            Assert.That(Group(catalog, "odd_name"), Is.EqualTo(McpToolGroups.Timeline));
        }

        [Test]
        public void ReadOnlyToolsWithAnAuthoringPrefixAreDiagnostics()
        {
            Assert.That(McpToolGroups.Derive("scene_browse_hierarchy"), Is.EqualTo(McpToolGroups.Diagnostics));
            Assert.That(McpToolGroups.Derive("inspect_write"), Is.EqualTo(McpToolGroups.Authoring));
            Assert.That(McpToolGroups.Derive("play_mode_status"), Is.EqualTo(McpToolGroups.Diagnostics));
            Assert.That(McpToolGroups.Derive("play_mode_play"), Is.EqualTo(McpToolGroups.Authoring));
        }

        [Test]
        public void InputToolsDeriveTheInputGroup()
        {
            Assert.That(McpToolGroups.Derive("input_pointer"), Is.EqualTo(McpToolGroups.Input));
            Assert.That(McpToolGroups.Known, Contains.Item(McpToolGroups.Input));
            Assert.That(McpToolGroups.IsKnown(McpToolGroups.Input), Is.True);
        }

        [Test]
        public void DefinitionsToolsDeriveTheDiagnosticsGroup()
        {
            Assert.That(McpToolGroups.Derive("definitions_list"), Is.EqualTo(McpToolGroups.Diagnostics));
            Assert.That(McpToolGroups.Derive("definitions_reload"), Is.EqualTo(McpToolGroups.Diagnostics),
                "Any future sibling must land where definitions_list is, not in code.");
        }

        [Test]
        public void AnimatorReadToolsAreDiagnosticsAndTheEditingOnesAuthoring()
        {
            Assert.That(McpToolGroups.Derive("animator_inspect"), Is.EqualTo(McpToolGroups.Diagnostics));
            Assert.That(McpToolGroups.Derive("animator_audit"), Is.EqualTo(McpToolGroups.Diagnostics));
            Assert.That(McpToolGroups.Derive("animator_add_layer"), Is.EqualTo(McpToolGroups.Authoring));
            Assert.That(McpToolGroups.Derive("animator_set_write_defaults"), Is.EqualTo(McpToolGroups.Authoring));
        }

        [Test]
        public void EveryLiveToolHasAKnownGroup()
        {
            foreach (var tool in ToolCatalog.Build().Tools)
            {
                Assert.That(McpToolGroups.IsKnown(tool.Group), Is.True, $"'{tool.Name}' is in group '{tool.Group}'");
            }
        }

        [Test]
        public void UnknownGroupAndOffThreadUndoAreDiscoveryErrors()
        {
            var bad = ToolCatalog.BuildFromTypes(new[] { typeof(BadGroup) });
            Assert.That(bad.Errors, Has.Some.Contains("unknown group 'misc'"));
            Assert.That(bad.TryGet("bad_group", out _), Is.False);

            var undo = ToolCatalog.BuildFromTypes(new[] { typeof(UndoOffThread) });
            Assert.That(undo.Errors, Has.Some.Contains("UndoGroup with MainThread = false"));
            Assert.That(undo.TryGet("undo_off_thread", out _), Is.False);
        }

        [Test]
        public void CatalogAndEndpointFilterByGroup()
        {
            var catalog = ToolCatalog.BuildFromTypes(new[] { typeof(Tools) });

            var json = catalog.ToJson(new[] { McpToolGroups.Rendering, McpToolGroups.Timeline });
            Assert.That(json["tools"].Select(t => t["name"].Value<string>()), Is.EquivalentTo(new[] { "render_compare_x", "odd_name" }));
            Assert.That(json["tools"][0]["group"], Is.Not.Null);

            var envelope = JObject.Parse(System.Text.Encoding.UTF8.GetString(catalog.CatalogEnvelopeUtf8(new[] { McpToolGroups.Rendering })));
            Assert.That(envelope["status"].Value<string>(), Is.EqualTo("success"));
            Assert.That(envelope["result"]["tools"].Count(), Is.EqualTo(1));
            Assert.That(ReferenceEquals(
                catalog.ToolsArrayUtf8(new[] { "rendering", "timeline" }, true),
                catalog.ToolsArrayUtf8(new[] { "timeline", "rendering" }, true)), Is.True, "Group order does not split the cache.");

            var text = JArray.Parse(catalog.ToolsArrayJson(new[] { McpToolGroups.Rendering }, mcpShape: true));
            Assert.That(text.Select(t => t["name"].Value<string>()), Is.EqualTo(new[] { "render_compare_x" }));
            Assert.That(text[0]["annotations"]["readOnlyHint"].Value<bool>(), Is.True);

            var runner = new ToolCallRunner(new McpMainThreadDispatcher(), new McpJobRegistry(), () => 250);
            var endpoint = new McpStreamableHttpEndpoint(() => catalog, runner.Run, () => "x");
            var body = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/list\"}";

            var filtered = endpoint.Handle("POST", null, body, "diagnostics");
            Assert.That(ToolsOf(filtered).Select(t => t["name"].Value<string>()), Is.EqualTo(new[] { "console_read_logs_x" }));

            var all = endpoint.Handle("POST", null, body, null);
            Assert.That(ToolsOf(all).Count, Is.EqualTo(4));

            var unknown = endpoint.Handle("POST", null, body, "misc");
            Assert.That(unknown.Status, Is.EqualTo(400));

            // Calls are not limited by the list filter: a client that narrowed its list can still
            // call a tool it learned about elsewhere.
            var call = endpoint.Handle("POST", null,
                "{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/call\",\"params\":{\"name\":\"render_compare_x\"}}", "diagnostics");
            Assert.That(call.Body["result"]["isError"], Is.Null);
        }

        [Test]
        public void ExcludeTakesAToolOutOfTheListAndRefusesItsCall()
        {
            var catalog = ToolCatalog.BuildFromTypes(new[] { typeof(Tools) });
            var runner = new ToolCallRunner(new McpMainThreadDispatcher(), new McpJobRegistry(), () => 250);
            var endpoint = new McpStreamableHttpEndpoint(() => catalog, runner.Run, () => "x");
            var list = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/list\"}";

            var listed = endpoint.Handle("POST", null, list, null, "odd_name,gameobject_*");
            Assert.That(ToolsOf(listed).Select(t => t["name"].Value<string>()),
                Is.EquivalentTo(new[] { "console_read_logs_x", "render_compare_x" }));

            var call = endpoint.Handle("POST", null,
                "{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/call\",\"params\":{\"name\":\"odd_name\"}}", null, "odd_name");
            Assert.That(call.Body["result"]["isError"].Value<bool>(), Is.True);
            Assert.That(call.Body["result"]["content"][0]["text"].Value<string>(),
                Does.Contain("tool_disabled").And.Contain("exclude=odd_name"));

            // A name that matches nothing is not an error: the tool set follows the installed packages.
            var absent = endpoint.Handle("POST", null, list, null, "timeline_*");
            Assert.That(ToolsOf(absent).Count, Is.EqualTo(4));
        }

        [Test]
        public void ReadOnlyLeavesOnlyTheToolsPublishedAsReadOnly()
        {
            var catalog = ToolCatalog.BuildFromTypes(new[] { typeof(Tools) });
            var runner = new ToolCallRunner(new McpMainThreadDispatcher(), new McpJobRegistry(), () => 250);
            var endpoint = new McpStreamableHttpEndpoint(() => catalog, runner.Run, () => "x");

            var listed = endpoint.Handle("POST", null, "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/list\"}", null, null, "1");
            var tools = ToolsOf(listed);
            Assert.That(tools.Select(t => t["name"].Value<string>()),
                Is.EquivalentTo(new[] { "console_read_logs_x", "render_compare_x" }));
            Assert.That(tools.All(t => t["annotations"]["readOnlyHint"].Value<bool>()), Is.True);

            var call = endpoint.Handle("POST", null,
                "{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/call\",\"params\":{\"name\":\"gameobject_create_x\"}}", null, null, "true");
            Assert.That(call.Body["result"]["isError"].Value<bool>(), Is.True);
            Assert.That(call.Body["result"]["content"][0]["text"].Value<string>(), Does.Contain("read-only"));

            var read = endpoint.Handle("POST", null,
                "{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"tools/call\",\"params\":{\"name\":\"console_read_logs_x\"}}", null, null, "1");
            Assert.That(read.Body["result"]["isError"], Is.Null);

            Assert.That(endpoint.Handle("POST", null, "{}", null, null, "maybe").Status, Is.EqualTo(400));
        }

        [Test]
        public void GroupsCombineWithExcludeAndKeepTheJobHelpers()
        {
            var filter = McpToolFilter.Parse("rendering", "render_capture_*", null, out var error);

            Assert.That(error, Is.Null);
            Assert.That(filter.Lists("render_compare", "rendering", true), Is.True);
            Assert.That(filter.Lists("render_capture_ab", "rendering", true), Is.False);
            Assert.That(filter.Lists("console_read_logs", "diagnostics", true), Is.False);
            Assert.That(filter.Lists("job_wait", "diagnostics", true), Is.True, "a narrowed client still has to follow a job");

            var readOnly = McpToolFilter.Parse("rendering", null, "1", out _);
            Assert.That(readOnly.Lists("job_wait", "diagnostics", true), Is.True);
            Assert.That(readOnly.Lists("job_cancel", "diagnostics", false), Is.False, "cancelling changes something");

            var explicitly = McpToolFilter.Parse(null, "job_*", null, out _);
            Assert.That(explicitly.Lists("job_status", "diagnostics", true), Is.False, "naming a helper turns it off like any other tool");
        }

        [TestCase("execute_code", "execute_code", true)]
        [TestCase("execute_code", "execute_code_x", false)]
        [TestCase("execute_*", "execute_code", true)]
        [TestCase("*_delete", "asset_delete", true)]
        [TestCase("*_delete", "asset_delete_all", false)]
        [TestCase("asset_*_package", "asset_export_package", true)]
        [TestCase("asset_*_package", "asset_package", false)]
        [TestCase("*", "anything", true)]
        public void ExcludePatternsMatchWholeNames(string pattern, string name, bool expected)
        {
            Assert.That(McpToolFilter.Matches(pattern, name), Is.EqualTo(expected));
        }

        [Test]
        public void TheSameFilterIsRenderedOnceWhateverOrderItWasWrittenIn()
        {
            var catalog = ToolCatalog.BuildFromTypes(new[] { typeof(Tools) });

            Assert.That(ReferenceEquals(
                catalog.McpToolsArrayUtf8(McpToolFilter.Parse(null, "odd_name,render_*", null, out _)),
                catalog.McpToolsArrayUtf8(McpToolFilter.Parse(null, "render_*,odd_name", null, out _))), Is.True);
            Assert.That(ReferenceEquals(
                catalog.McpToolsArrayUtf8(McpToolFilter.None),
                catalog.ToolsArrayUtf8(null, true)), Is.True, "an empty filter is the ordinary list");
        }

        // The endpoint splices cached text in as JRaw, so the array only exists once serialised.
        private static JArray ToolsOf(EndpointResponse response) =>
            (JArray)JObject.Parse(response.Text)["result"]["tools"];

        private static string Group(ToolCatalog catalog, string name)
        {
            Assert.That(catalog.TryGet(name, out var descriptor), Is.True, name);
            return descriptor.Group;
        }
    }
}
