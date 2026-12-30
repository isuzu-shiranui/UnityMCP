using System.Globalization;
using System.Text.Json.Nodes;
using IsuzuUnityCli.Cli;
using IsuzuUnityCli.Discovery;
using IsuzuUnityCli.Http;
using UnityMCP.Editor.Core;

namespace IsuzuUnityCli.Commands;

/// <remarks>
/// A call returns once its work is over, not once the Editor has accepted it. Answering 'deferred'
/// or a job id sent the caller back for another look, and each look was another round trip for an
/// agent that re-sends its whole context every time; a caller that moved on instead read state
/// from before the change.
/// </remarks>
public static class CallCommand
{
    private const double PlayWaitSeconds = 60;
    private const double JobWaitSeconds = 120;
    private const double CompileWaitSeconds = 300;

    public static async Task<int> Run(
        ParsedArgs parsed,
        CommandContext context,
        int pollIntervalMs = 250,
        int unauthorizedGraceMs = 15000)
    {
        var tool = parsed.Positional.Count > 0 ? parsed.Positional[0] : "";

        if (tool.Length == 0)
        {
            context.Err.WriteLine("Which tool? Run `isuzu-unity-cli tools` to see what this Editor publishes.");
            return 2;
        }

        if (parsed.Positional.Count > 1)
        {
            // Dropping them sent the tool something other than what was typed, and it answered
            // about that without a word. A PowerShell function passing its arguments on splits
            // 1,0,2 into three words, which is the usual way to get here.
            throw new CliException(
                $"Unused words after '{tool}': {string.Join(' ', parsed.Positional.Skip(1))}. Every "
                + "argument is --name value; quote a value that contains spaces or commas: --position '1,0,2'.",
                2);
        }

        var bare = parsed.HasFlag("bare");

        if (bare && tool != "execute_code")
        {
            throw new CliException($"--bare prints the value a snippet returned, so it goes with execute_code, not '{tool}'.", 2);
        }

        if (bare && (parsed.HasFlag("raw") || parsed.HasFlag("no-wait")))
        {
            throw new CliException("--bare prints only the returned value, so it cannot be combined with --raw or --no-wait.", 2);
        }

        var args = ToolArguments.Build(tool, parsed, readStdin: () => context.In.ReadToEnd());
        var timeout = WaitSeconds(parsed.Option("wait-timeout"));

        if (LocalImageTools.Run(tool, args, parsed, context) is { } answered)
        {
            return answered;
        }

        var instance = context.ResolveInstance(parsed);
        var raw = parsed.HasFlag("raw");
        StageTrace.Mark("resolved");
        var compiledBefore = tool == "asset_refresh" && !parsed.HasFlag("no-wait")
            ? await LastCompile(context, instance)
            : null;
        Envelope envelope;
        (envelope, instance) = await Send(context, instance, tool, args, pollIntervalMs);

        if (!parsed.HasFlag("no-wait") && !envelope.IsError && envelope.Result is JsonObject result)
        {
            if (Text(result["state"]) == "running" && Text(result["jobId"]) is { Length: > 0 } jobId)
            {
                try
                {
                    return await FollowJob(
                        context, instance, jobId, raw, timeout ?? JobWaitSeconds, pollIntervalMs, unauthorizedGraceMs,
                        async (value, current) =>
                        {
                            if (tool == "asset_refresh" && Flag((value as JsonObject)?["compiling"]))
                            {
                                return await AwaitCompile(
                                    context, current, timeout ?? CompileWaitSeconds, pollIntervalMs, unauthorizedGraceMs);
                            }

                            Print(context, value, bare);
                            return 0;
                        });
                }
                catch (UnityError e) when (tool == "asset_refresh" && e.Code == "job_interrupted"
                    && e.InnerException is not UnityError { Code: "editor_exited" })
                {
                    // The reload a refresh sets off takes the job with it. Only status is read from
                    // here on, so the refresh is not repeated.
                    return await AwaitCompile(
                        context, instance, timeout ?? CompileWaitSeconds, pollIntervalMs, unauthorizedGraceMs,
                        interrupted: true, compiledBefore);
                }
            }

            if (tool == "asset_refresh" && !raw && Flag(result["compiling"]))
            {
                return await AwaitCompile(
                    context, instance, timeout ?? CompileWaitSeconds, pollIntervalMs, unauthorizedGraceMs);
            }

            if (tool is "play_mode_play" or "play_mode_stop" && Flag(result["deferred"]))
            {
                var play = tool == "play_mode_play";
                return await AwaitPlayMode(
                    context, instance, play, play && Flag(result["paused"]), raw, timeout ?? PlayWaitSeconds,
                    pollIntervalMs, unauthorizedGraceMs);
            }
        }

        if (bare && !envelope.IsError)
        {
            Print(context, envelope.Result, bare);
            StageTrace.Mark("reported");
            return 0;
        }

        var code = context.Report(envelope, raw);
        StageTrace.Mark("reported");
        return code;
    }

    /// <summary>Prints a result, or with <paramref name="bare"/> only the value a snippet returned.</summary>
    /// <remarks>
    /// Whatever else the reply carries goes to stderr: a log line or an unsaved scene that --bare
    /// dropped would look like a snippet that had nothing to say.
    /// </remarks>
    private static void Print(CommandContext context, JsonNode? result, bool bare)
    {
        if (!bare || result is not JsonObject reply)
        {
            JsonOutput.Print(context.Out, result, context.Indented);
            return;
        }

        if (reply["returnValue"] is { } value)
        {
            if (Text(value) is { } text)
            {
                context.Out.WriteLine(text);
            }
            else
            {
                JsonOutput.Print(context.Out, value, context.Indented);
            }
        }

        var rest = new JsonObject();

        foreach (var pair in reply)
        {
            if (pair.Key != "returnValue" && pair.Value is not null && Text(pair.Value) != "")
            {
                rest[pair.Key] = pair.Value.DeepClone();
            }
        }

        if (rest.Count > 0)
        {
            JsonOutput.Print(context.Err, rest, indented: false);
        }
    }

    /// <summary>Waits out the compile and domain reload a refresh started, and answers with how it ended.</summary>
    private static async Task<int> AwaitCompile(
        CommandContext context,
        InstanceDescriptor instance,
        double timeout,
        int pollIntervalMs,
        int unauthorizedGraceMs,
        bool interrupted = false,
        string? compiledBefore = null)
    {
        var outcome = await EditorPoller.Poll(
            context,
            instance,
            (target, token) => context.Client.SendAsync(
                target, HttpMethod.Post, "/tools/compile_status", "{}", Idempotency.Safe, token),
            envelope => envelope.IsError || (interrupted ? Idle(envelope.Result) : Compiled(envelope.Result)),
            null,
            timeout,
            pollIntervalMs,
            unauthorizedGraceMs,
            readFirst: false);

        if (outcome.TimedOut)
        {
            context.Err.WriteLine(outcome.Unreachable is not null
                ? $"The Editor could not be reached when the {Format(timeout)}s wait for its compile ran out. {outcome.Unreachable}"
                : $"The compile the refresh started had not finished after {Format(timeout)}s. isuzu-unity-cli wait picks it up again.");
            return outcome.Unreachable is not null
                ? EditorHold.TimedOut
                : EditorHold.Report(context, await EditorHold.Read(context, outcome.Instance));
        }

        if (outcome.Last!.IsError)
        {
            return context.Report(outcome.Last, raw: false);
        }

        var status = (JsonObject)outcome.Last.Result!;

        // A lost connection does not say that the refresh compiled anything, and the status then still
        // describes the compile before it.
        if (interrupted && (compiledBefore is null || (Text(status["completedAt"]) ?? "") == compiledBefore))
        {
            context.ReportError(
                "job_interrupted",
                "The connection was lost during the refresh, and no compile is known to have finished since it was "
                + "asked for. Whether the refresh finished is unknown; it was not repeated.");
            return 1;
        }

        var succeeded = Flag(status["succeeded"]);
        var answer = new JsonObject { ["refreshed"] = true, ["compiled"] = true, ["succeeded"] = succeeded };

        if (!succeeded)
        {
            answer["errorCount"] = status["errorCount"]?.DeepClone();
            answer["messages"] = status["messages"]?.DeepClone();
        }

        JsonOutput.Print(context.Out, answer, context.Indented);

        if (!succeeded)
        {
            context.ReportError("compile_failed", "The assets were refreshed, but the scripts do not compile.");
            return 1;
        }

        return 0;
    }

    /// <summary>
    /// Whether a compile has ended. <c>completedAt</c> is erased when one starts, so its presence
    /// tells an ended compile from one whose reload is still to come.
    /// </summary>
    private static bool Compiled(JsonNode? result) =>
        Idle(result) && Text(((JsonObject)result!)["completedAt"]) is { Length: > 0 };

    private static bool Idle(JsonNode? result) =>
        result is JsonObject status && status.ContainsKey("isCompiling")
        && !Flag(status["isCompiling"]) && !Flag(status["isUpdating"]);

    /// <summary>When the last compile ended: empty when none has, null when the Editor did not say.</summary>
    private static async Task<string?> LastCompile(CommandContext context, InstanceDescriptor instance)
    {
        try
        {
            var reply = await context.Client.SendAsync(
                instance, HttpMethod.Post, "/tools/compile_status", "{}", Idempotency.Safe, context.Cancellation);
            return !reply.IsError && reply.Result is JsonObject status && status.ContainsKey("isCompiling")
                ? Text(status["completedAt"]) ?? ""
                : null;
        }
        catch (UnityError)
        {
            return null;
        }
    }

    /// <summary>Sends the call, and sends it again while the Editor has not run it because it is reloading.</summary>
    /// <remarks>
    /// Each of these means the tool never ran: a refused connection delivered nothing, a rejected
    /// token stopped the request at the door, and a server going down for a domain reload fails
    /// what it had queued before starting it. A reload is what the call before this one - a
    /// compile, entering play mode - usually set off, and the Editor comes back on another port
    /// with another token, so the descriptor is read again each time.
    /// </remarks>
    private static async Task<(Envelope Envelope, InstanceDescriptor Instance)> Send(
        CommandContext context,
        InstanceDescriptor instance,
        string tool,
        JsonObject args,
        int retryIntervalMs)
    {
        var since = System.Diagnostics.Stopwatch.StartNew();

        while (true)
        {
            try
            {
                return (await context.Client.PostAsync(instance, "/tools/" + tool, args, context.Cancellation), instance);
            }
            catch (UnityError e) when ((ToolCallReplayPolicy.CanReplay(e.Code, hasJob: false) || e.HttpStatus == 401)
                && since.Elapsed.TotalSeconds < ReloadGraceSeconds)
            {
                await Task.Delay(Math.Max(retryIntervalMs, 1), context.Cancellation);

                try
                {
                    instance = context.RefreshInstance(instance);
                }
                catch (CliException)
                {
                    // The descriptor is rewritten during the reload; the next attempt reads it again.
                }
            }
        }
    }

    private const double ReloadGraceSeconds = 30;

    private static async Task<int> FollowJob(
        CommandContext context,
        InstanceDescriptor instance,
        string jobId,
        bool raw,
        double timeout,
        int pollIntervalMs,
        int unauthorizedGraceMs,
        Func<JsonNode?, InstanceDescriptor, Task<int>> deliver)
    {
        var path = "/jobs/" + Uri.EscapeDataString(jobId);
        string? announced = null;

        var outcome = await EditorPoller.Poll(
            context,
            instance,
            async (target, token) =>
            {
                UnityError Lost(UnityError? cause) => new("job_interrupted",
                    $"Job {jobId} lost its server. The original call was not repeated; check its effects before repeating it.",
                    409, cause);

                try
                {
                    var reply = await context.Client.GetAsync(target, path, token, retry: false);

                    // The Editor named this job itself, so one it no longer knows went with a domain reload.
                    return reply.IsError && reply.ErrorCode == "job_not_found" ? throw Lost(null) : reply;
                }
                catch (UnityError error) when (error.Code == "job_not_found" || (error.Code != "job_interrupted"
                    && (error.HttpStatus is null || error.Code is "server_stopped" or "non_json" or "editor_exited")))
                {
                    throw Lost(error);
                }
            },
            envelope => envelope.IsError || Text((envelope.Result as JsonObject)?["status"]) != "running",
            envelope =>
            {
                // A stall or a progress window passes on its own, and when it does not, the
                // timeout below says so. Only a question has to be heard while there is time to answer.
                if (CommandContext.RunningMessage(envelope.Result) is { } notice
                    && CommandContext.NeedsAnswer(notice) && notice != announced)
                {
                    context.Err.WriteLine(notice);
                    announced = notice;
                }
            },
            timeout,
            pollIntervalMs,
            unauthorizedGraceMs,
            readFirst: false);

        if (outcome.TimedOut)
        {
            context.Err.WriteLine(outcome.Unreachable is not null
                ? $"job {jobId} could not be reached when the {Format(timeout)}s wait ran out. {outcome.Unreachable}"
                : $"job {jobId} is still running after {Format(timeout)}s and keeps running in the Editor. "
                  + $"isuzu-unity-cli jobs {jobId} --wait picks it up again. --wait-timeout <seconds> on the call waits longer.");
            return outcome.Unreachable is not null
                ? EditorHold.TimedOut
                : EditorHold.Report(context, await EditorHold.Read(context, outcome.Instance));
        }

        var last = outcome.Last!;

        if (raw || last.IsError)
        {
            var code = context.Report(last, raw);
            return code != 0 || Text((last.Result as JsonObject)?["status"]) == "completed" ? code : 1;
        }

        var job = last.Result as JsonObject ?? new JsonObject();

        switch (Text(job["status"]))
        {
            case "completed":
                return await deliver(job["result"], outcome.Instance);

            case "cancelled":
                context.ReportError("job_cancelled", $"Job {jobId} was cancelled before it ran.");
                return 1;

            default:
                context.ReportError(Text(job["errorCode"]) ?? "job_failed", Text(job["error"]) ?? $"Job {jobId} failed.");
                return 1;
        }
    }

    private static async Task<int> AwaitPlayMode(
        CommandContext context,
        InstanceDescriptor instance,
        bool play,
        bool paused,
        bool raw,
        double timeout,
        int pollIntervalMs,
        int unauthorizedGraceMs)
    {
        var action = play ? "play" : "stop";

        var outcome = await EditorPoller.Poll(
            context,
            instance,
            (target, token) => context.Client.SendAsync(
                target, HttpMethod.Post, "/tools/play_mode_status", "{}", Idempotency.Safe, token),
            envelope => envelope.IsError || Refused(envelope.Result, action) is not null || Reached(envelope.Result, play, paused),
            null,
            timeout,
            pollIntervalMs,
            unauthorizedGraceMs,
            readFirst: false);

        if (outcome.TimedOut)
        {
            if (outcome.Last is not null)
            {
                context.Report(outcome.Last, raw);
            }

            context.Err.WriteLine(outcome.Unreachable is not null
                ? $"The Editor could not be reached when the {Format(timeout)}s wait for play mode to {action} ran out. {outcome.Unreachable}"
                : $"Play mode had not finished changing after {Format(timeout)}s. play_mode_status shows where it is.");
            return outcome.Unreachable is not null
                ? EditorHold.TimedOut
                : EditorHold.Report(context, await EditorHold.Read(context, outcome.Instance));
        }

        var last = outcome.Last!;

        if (!last.IsError && Refused(last.Result, action) is { } reason)
        {
            context.Report(last, raw);
            context.ReportError("play_refused", reason);
            return 1;
        }

        return context.Report(last, raw);
    }

    /// <summary>Whether the status shows the requested state with nothing left pending.</summary>
    /// <remarks>
    /// An Editor without the 'pending' field is judged by the state alone, which a request made a
    /// moment earlier from somewhere else can also satisfy.
    /// </remarks>
    private static bool Reached(JsonNode? result, bool play, bool paused)
    {
        if (result is not JsonObject status || Flag(status["isPlaying"]) != play)
        {
            return false;
        }

        if (status["pending"] is not null)
        {
            return false;
        }

        return !paused || Flag(status["isPaused"]);
    }

    private static string? Refused(JsonNode? result, string action)
    {
        if ((result as JsonObject)?["refused"] is not JsonObject refused || Text(refused["action"]) != action)
        {
            return null;
        }

        return Text(refused["reason"]) ?? $"The Editor did not {action} play mode.";
    }

    private static double? WaitSeconds(string? value)
    {
        if (value is null)
        {
            return null;
        }

        if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
            || !double.IsFinite(parsed) || parsed <= 0 || parsed > int.MaxValue / 1000)
        {
            throw new CliException(
                $"--wait-timeout expects a positive number of seconds, at most {int.MaxValue / 1000}, not '{value}'.", 2);
        }

        return parsed;
    }

    private static string? Text(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static bool Flag(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<bool>(out var on) && on;

    private static string Format(double seconds) => seconds.ToString("0.###", CultureInfo.InvariantCulture);
}
