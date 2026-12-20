using System;

using Newtonsoft.Json.Linq;

using UnityMCP.Editor.Core;
using UnityMCP.Editor.Core.Attributes;

namespace UnityMCP.Editor.Tools
{
    /// <summary>
    /// Lets an MCP client follow a call that outlived the sync window. The REST client has
    /// <c>GET /jobs/&lt;id&gt;</c> for this; MCP has only tools, so the same lookup is a tool.
    /// </summary>
    internal static class JobTools
    {
        [McpTool(
            "job_status",
            "Fetch the state and result of a job id returned by a tool call that was still running. " +
            "Poll this instead of repeating the original call: the work is in progress and repeating it would run it twice. " +
            "Status is running, completed, failed or cancelled; completed carries the result.",
            Idempotency = McpIdempotency.Safe,
            MainThread = false)]
        public static JObject Status([McpArg("job_id", "The job id from the earlier response.")] string jobId)
        {
            if (string.IsNullOrWhiteSpace(jobId))
            {
                throw new McpToolException("invalid_params", "'job_id' is required.");
            }

            if (!McpServiceManager.Instance.TryGetService<McpHttpServer>(out var server))
            {
                throw new McpToolException("server_unavailable", "The MCP server is not running.", 503);
            }

            if (!server.Jobs.TryGet(jobId, out var entry))
            {
                throw new McpToolException(
                    "job_not_found",
                    $"No job '{jobId}'. A record is kept for ten minutes after a job finishes and none " +
                    "survives a domain reload, so a job that ran to completion and one that a reload cut " +
                    "short both end up here and cannot be told apart from this side. Read back whatever " +
                    "the work would have changed. A job whose own work reloads the domain - a settings " +
                    "write that saves assets, a recompile, entering Play Mode - reaches this every time.",
                    404);
            }

            return server.JobDetail(entry);
        }

        /// <summary>The longest one <c>job_wait</c> holds its request open.</summary>
        /// <remarks>
        /// Under the sixty seconds most MCP clients give a request. A wait cut off by the client
        /// reads as a failed tool, where one that answers "still running" can simply be asked again.
        /// </remarks>
        internal const int MaxWaitSeconds = 50;

        [McpTool(
            "job_wait",
            "Wait for a job to end and return its result, instead of polling job_status. Answers as soon as " +
            "the job completes, fails or is cancelled. If it is still running when timeout_seconds runs out, " +
            "the answer has status running and says what holds the Editor; call job_wait again.",
            Idempotency = McpIdempotency.Safe,
            MainThread = false)]
        public static JObject Wait(
            [McpArg("job_id", "The job id from the earlier response.")] string jobId,
            [McpArg("timeout_seconds", "How long to wait, from 1 to 50. Longer waits are split into several calls.")]
            int timeoutSeconds = 25)
        {
            var server = Find(jobId, out var entry);
            var seconds = Math.Max(1, Math.Min(MaxWaitSeconds, timeoutSeconds));

            entry.WaitForEnd(seconds * 1000, () => server.IsRunning);

            var payload = server.JobDetail(entry);

            if (entry.Status == "running")
            {
                payload["hint"] = $"Still running after {seconds} s. Call job_wait again; do not repeat the original call.";
            }

            return payload;
        }

        [McpTool(
            "job_cancel",
            "Cancel a job that has not started. Work already running on the Editor main thread cannot be " +
            "interrupted: the answer then has cancelled false and outcome already_started, and its side " +
            "effects must be assumed to happen.")]
        public static JObject Cancel([McpArg("job_id", "The job id from the earlier response.")] string jobId)
        {
            var server = Find(jobId, out var entry);
            var cancelled = entry.Item.TryAbandon();
            var payload = server.JobDetail(entry);

            payload["cancelled"] = cancelled;
            payload["outcome"] = cancelled ? "cancelled_before_start" : "already_started";
            return payload;
        }

        private static McpHttpServer Find(string jobId, out McpJobRegistry.JobEntry entry)
        {
            if (string.IsNullOrWhiteSpace(jobId))
            {
                throw new McpToolException("invalid_params", "'job_id' is required.");
            }

            if (!McpServiceManager.Instance.TryGetService<McpHttpServer>(out var server))
            {
                throw new McpToolException("server_unavailable", "The MCP server is not running.", 503);
            }

            if (!server.Jobs.TryGet(jobId, out entry))
            {
                throw new McpToolException(
                    "job_not_found",
                    $"No job '{jobId}'. A record is kept for ten minutes after a job finishes and none " +
                    "survives a domain reload, so a job that ran to completion and one that a reload cut " +
                    "short both end up here and cannot be told apart from this side. Read back whatever " +
                    "the work would have changed.",
                    404);
            }

            return server;
        }
    }
}
