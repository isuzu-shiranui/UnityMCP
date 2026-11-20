using System;
using System.Collections.Generic;
using System.Linq;

namespace UnityMCP.Editor.Core
{
    /// <summary>
    /// The groups a tool can belong to, and the rule that assigns one when the attribute does not.
    /// </summary>
    /// <remarks>
    /// A client that loads every tool spends context on the ones it will never call and picks
    /// the wrong one more often. Groups let a client ask for a subset: <c>/mcp?group=diagnostics</c>
    /// or <c>isuzu-unity-cli tools --group rendering</c>. The default comes from the name
    /// prefix so existing tools need no annotation; <see cref="Attributes.McpToolAttribute.Group"/>
    /// overrides it for the few whose prefix says one thing and their use says another.
    /// </remarks>
    internal static class McpToolGroups
    {
        public const string Diagnostics = "diagnostics";
        public const string Authoring = "authoring";
        public const string Rendering = "rendering";
        public const string Timeline = "timeline";
        public const string Build = "build";
        public const string Code = "code";
        public const string Input = "input";

        public static readonly string[] Known = { Diagnostics, Authoring, Rendering, Timeline, Build, Code, Input };

        // Read-only tools whose prefix otherwise lands them in authoring.
        private static readonly HashSet<string> DiagnosticNames = new(StringComparer.Ordinal)
        {
            "play_mode_status",
            "scene_browse_hierarchy",
            "scene_list",
            "inspect_read",
            "inspect_list",
            "asset_find",
            "asset_info",
            "capture_screenshot",
            "animator_inspect",
            "animator_audit",
        };

        private static readonly (string Prefix, string Group)[] PrefixRules =
        {
            ("console_", Diagnostics),
            ("compile_", Diagnostics),
            ("test_", Diagnostics),
            ("editor_", Diagnostics),
            ("job_", Diagnostics),
            ("project_", Diagnostics),
            ("definitions_", Diagnostics),
            ("animator_", Authoring),
            ("gameobject_", Authoring),
            ("inspect_", Authoring),
            ("asset_", Authoring),
            ("scene_", Authoring),
            ("prefab_", Authoring),
            ("menu_", Authoring),
            ("play_mode_", Authoring),
            ("render_", Rendering),
            ("shader_", Rendering),
            ("material_", Rendering),
            ("gpu_", Rendering),
            ("ui_", Diagnostics),
            ("memory_", Diagnostics),
            ("package_", Diagnostics),
            ("timeline_", Timeline),
            ("recorder_", Timeline),
            ("build_", Build),
            ("input_", Input),
            ("execute_", Code),
            ("reflect_", Code),
        };

        public static bool IsKnown(string group) => Array.IndexOf(Known, group) >= 0;

        /// <summary>The group a tool name falls into by its prefix; <see cref="Code"/> when none matches.</summary>
        public static string Derive(string name)
        {
            if (DiagnosticNames.Contains(name))
            {
                return Diagnostics;
            }

            foreach (var (prefix, group) in PrefixRules)
            {
                if (name.StartsWith(prefix, StringComparison.Ordinal))
                {
                    return group;
                }
            }

            return Code;
        }

        /// <summary>
        /// Parses a comma-separated group list as it arrives in a query string. Unknown names
        /// are returned so the caller can refuse them rather than silently serve nothing.
        /// </summary>
        public static IReadOnlyList<string> Parse(string query, out IReadOnlyList<string> unknown)
        {
            var groups = (query ?? string.Empty)
                .Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(g => g.Trim().ToLowerInvariant())
                .Where(g => g.Length > 0)
                .Distinct()
                .ToList();

            unknown = groups.Where(g => !IsKnown(g)).ToList();
            return groups;
        }
    }

    /// <summary>
    /// What one MCP connection is offered: the groups, the names taken out, and whether only
    /// read-only tools remain. Read from the query string of the URL the client was given.
    /// </summary>
    /// <remarks>
    /// Groups narrow <c>tools/list</c> only, as they always have. An excluded tool, or one hidden
    /// by <c>readonly</c>, is also refused on <c>tools/call</c>: the person who wrote the URL
    /// asked for the tool to be off, and a model can call a name it remembers from another
    /// session. This is not a security boundary. The same token calls every tool over
    /// <c>/tools/&lt;name&gt;</c>, so it keeps a tool out of a model's hands, not out of a
    /// program's.
    /// </remarks>
    internal sealed class McpToolFilter
    {
        /// <summary>The tools a client needs to follow a call that became a job.</summary>
        public static readonly string[] JobHelpers = { "job_status", "job_wait", "job_cancel" };

        public static readonly McpToolFilter None = new(Array.Empty<string>(), Array.Empty<string>(), false);

        private readonly string[] excluded;

        public McpToolFilter(IReadOnlyList<string> groups, IReadOnlyList<string> excluded, bool readOnly)
        {
            this.Groups = groups ?? Array.Empty<string>();
            this.excluded = (excluded ?? Array.Empty<string>()).OrderBy(e => e, StringComparer.Ordinal).ToArray();
            this.ReadOnly = readOnly;
        }

        public IReadOnlyList<string> Groups { get; }

        public IReadOnlyList<string> Excluded => this.excluded;

        public bool ReadOnly { get; }

        /// <summary>Whether this narrows anything beyond the groups.</summary>
        public bool Restricts => this.ReadOnly || this.excluded.Length > 0;

        /// <summary>A stable name for the selection, for caching what it renders to.</summary>
        public string Key =>
            string.Join(",", this.Groups.OrderBy(g => g, StringComparer.Ordinal))
            + "|" + string.Join(",", this.excluded)
            + "|" + (this.ReadOnly ? "ro" : "rw");

        /// <summary>
        /// Reads <c>group</c>, <c>exclude</c> and <c>readonly</c> as they arrive in a query string.
        /// </summary>
        /// <param name="error">Why the query was refused, or null.</param>
        public static McpToolFilter Parse(string groupQuery, string excludeQuery, string readOnlyQuery, out string error)
        {
            error = null;

            var groups = McpToolGroups.Parse(groupQuery, out var unknown);
            if (unknown.Count > 0)
            {
                error = $"Unknown tool group '{unknown[0]}'. Known: {string.Join(", ", McpToolGroups.Known)}.";
                return None;
            }

            // Names are not checked against the catalog: which tools exist depends on the
            // packages a project has, and a URL that turns off timeline_* has to keep working
            // in a project without Timeline.
            var excluded = (excludeQuery ?? string.Empty)
                .Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(e => e.Trim())
                .Where(e => e.Length > 0)
                .Distinct(StringComparer.Ordinal)
                .ToList();

            var readOnly = false;
            var flag = (readOnlyQuery ?? string.Empty).Trim().ToLowerInvariant();

            switch (flag)
            {
                case "":
                case "0":
                case "false":
                    break;

                case "1":
                case "true":
                    readOnly = true;
                    break;

                default:
                    error = $"readonly takes 1 or 0, not '{readOnlyQuery}'.";
                    return None;
            }

            return new McpToolFilter(groups, excluded, readOnly);
        }

        /// <summary>Whether <c>tools/list</c> shows the tool.</summary>
        public bool Lists(string name, string group, bool safe)
        {
            if (this.Refusal(name, safe) != null)
            {
                return false;
            }

            // A client can only follow a job with tools this list shows it, whatever groups it asked for.
            return this.Groups.Count == 0 || this.Groups.Contains(group) || Array.IndexOf(JobHelpers, name) >= 0;
        }

        /// <summary>Why <c>tools/call</c> refuses the tool on this connection, or null when it does not.</summary>
        public string Refusal(string name, bool safe)
        {
            foreach (var pattern in this.excluded)
            {
                if (Matches(pattern, name))
                {
                    return $"'{name}' is turned off for this connection by exclude={pattern} in the server URL the client was given.";
                }
            }

            if (this.ReadOnly && !safe)
            {
                return $"'{name}' can change something, and this connection is read-only (readonly=1 in the server URL the client was given).";
            }

            return null;
        }

        /// <summary>Whether <paramref name="name"/> matches a pattern in which <c>*</c> stands for any run of characters.</summary>
        internal static bool Matches(string pattern, string name)
        {
            if (pattern.IndexOf('*') < 0)
            {
                return string.Equals(pattern, name, StringComparison.Ordinal);
            }

            var parts = pattern.Split('*');
            var position = 0;

            for (var i = 0; i < parts.Length; i++)
            {
                var part = parts[i];

                if (i == 0)
                {
                    if (!name.StartsWith(part, StringComparison.Ordinal))
                    {
                        return false;
                    }

                    position = part.Length;
                    continue;
                }

                if (i == parts.Length - 1)
                {
                    return name.Length - position >= part.Length && name.EndsWith(part, StringComparison.Ordinal);
                }

                var found = name.IndexOf(part, position, StringComparison.Ordinal);
                if (found < 0)
                {
                    return false;
                }

                position = found + part.Length;
            }

            return true;
        }
    }
}
