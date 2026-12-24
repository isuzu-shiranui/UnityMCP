using System.Text.Json.Nodes;
using IsuzuUnityCli.Cli;
using IsuzuUnityCli.Discovery;
using IsuzuUnityCli.Housekeeping;
using IsuzuUnityCli.Http;

namespace IsuzuUnityCli.Commands;

/// <summary>Everything a command touches outside its arguments, so tests can substitute each piece.</summary>
public sealed class CommandContext
{
    public TextWriter Out { get; init; } = Console.Out;
    public TextWriter Err { get; init; } = Console.Error;
    /// <summary>
    /// Piped input is read as UTF-8. Console.In decodes it with the console code page, which on a
    /// Japanese Windows turns a UTF-8 snippet from a bash heredoc into mojibake.
    /// </summary>
    public TextReader In { get; init; } = Console.IsInputRedirected
        ? new StreamReader(Console.OpenStandardInput(), new System.Text.UTF8Encoding(false))
        : Console.In;
    public string WorkingDirectory { get; init; } = Directory.GetCurrentDirectory();
    public Func<IReadOnlyList<InstanceDescriptor>> ReadDescriptors { get; init; } = () => DescriptorStore.ReadAll();

    /// <summary>
    /// Every descriptor on disk, including those of Editors that have since closed.
    /// Uninstall needs them to find the project roots whose configs it wrote into, which the
    /// live list cannot supply because it refuses to run while an Editor is open.
    /// </summary>
    public Func<IReadOnlyList<InstanceDescriptor>> ReadAllDescriptors { get; init; } =
        () => DescriptorStore.ReadAll(isAlive: _ => true);

    /// <summary>This executable's own path, which the stdio agents record as the command to run.</summary>
    public string ExecutablePath { get; init; } = Environment.ProcessPath ?? "isuzu-unity-cli";

    private UnityHttpClient? _client;

    /// <remarks>
    /// Built on first use from <see cref="ReadDescriptors"/>, so a context given its descriptors in
    /// memory is not told its Editor has gone because no file on disk names it.
    /// </remarks>
    public UnityHttpClient Client
    {
        get => _client ??= new UnityHttpClient(published: Publishes);
        init => _client = value;
    }

    private bool Publishes(InstanceDescriptor instance)
    {
        var key = ProjectKey.Of(instance.ProjectPath);

        return key is null || ReadDescriptors().Any(candidate =>
            ProjectKey.Of(candidate.ProjectPath) == key && (instance.Pid <= 0 || candidate.Pid == instance.Pid));
    }
    public CancellationToken Cancellation { get; init; }

    /// <summary>
    /// Whether printed JSON is indented. Stated rather than sensed: <see cref="Out"/> is
    /// substitutable, so reading the process's own stdout here would describe a writer this
    /// context may not be using. <c>Program.Main</c> decides it once from the real stdout.
    /// </summary>
    public bool Indented { get; init; }

    /// <summary>
    /// Where an inline image is written instead of being printed. A screenshot costs about 940
    /// tokens as a picture and 89,000 as base64 in a terminal, and only the caller knows which
    /// way the answer is travelling.
    /// </summary>
    public string CaptureDirectory { get; init; } =
        Path.Combine(Path.GetTempPath(), "isuzu-unity-cli");

    /// <summary>
    /// Where the release check keeps its answer. Substitutable so a test is not answered by
    /// whatever this machine happened to cache.
    /// </summary>
    public string? ReleaseCachePath { get; init; }

    /// <summary>
    /// How the newest release is asked for. Substitutable so a test neither reaches GitHub nor is
    /// answered by whichever release happens to be newest while it runs.
    /// </summary>
    public Func<CancellationToken, Task<string>> FetchRelease { get; init; } = ReleaseCheck.FromGitHub;

    /// <summary>
    /// Whether an Editor answers /health with its own token, which only the Editor that published
    /// the token can do. Substitutable so a test decides without a server.
    /// </summary>
    public Func<InstanceDescriptor, CancellationToken, bool> AnswersHealth { get; init; } =
        (descriptor, cancellation) => HealthProbe.Answers(descriptor, TimeSpan.FromSeconds(2), cancellation);

    /// <param name="exactOnly">Leaves out the substring match, for a selection a whole session is bound to.</param>
    public InstanceDescriptor ResolveInstance(ParsedArgs parsed, bool exactOnly = false)
    {
        return InstanceResolver.Resolve(ReadDescriptors(), parsed.Option("project"), WorkingDirectory, exactOnly);
    }

    public InstanceDescriptor RefreshInstance(
        InstanceDescriptor selected,
        string howToSwitch = InstanceResolver.SwitchByCommand,
        CancellationToken cancellation = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(Cancellation, cancellation);
        var token = linked.Token;

        return InstanceResolver.Refresh(ReadDescriptors(), selected, howToSwitch, descriptor => AnswersHealth(descriptor, token));
    }

    /// <summary>
    /// Prints an envelope the way the user asked for it and returns the exit code. A call that is
    /// still running also gets the Editor's explanation on stderr, where a reader watching the
    /// terminal sees why nothing is coming back.
    /// </summary>
    /// <param name="announced">The explanation was already printed while waiting, so it is not repeated.</param>
    public int Report(Envelope envelope, bool raw, bool announced = false)
    {
        if (raw)
        {
            // The envelope carries the same picture the result does, so --raw needs the same
            // treatment: printed, a screenshot costs about ninety times what it does as a file.
            ReportWritten(InlineImage.Externalise(envelope.Raw, CaptureDirectory));
            JsonOutput.Print(Out, envelope.Raw, Indented);
            if (!announced) ReportRunning(envelope);
            return envelope.IsError ? 1 : 0;
        }

        if (envelope.IsError)
        {
            ReportError(envelope.ErrorCode, envelope.ErrorMessage ?? "unknown");
            return 1;
        }

        var result = WithPaging(envelope);
        var written = InlineImage.Externalise(result, CaptureDirectory);
        JsonOutput.Print(Out, result, Indented);
        ReportWritten(written);
        if (!announced) ReportRunning(envelope);
        return 0;
    }

    /// <summary>Puts the envelope's paging keys back on the result before it is printed.</summary>
    /// <remarks>
    /// The Editor hoists 'truncated' and 'next' out of the result and onto the envelope, and only
    /// --raw prints the envelope. Without this a listing that stopped early prints exactly like a
    /// complete one, and the caller never learns that there is more.
    /// </remarks>
    private static JsonNode? WithPaging(Envelope envelope)
    {
        if (envelope.Raw is not JsonObject raw || envelope.Result is not JsonObject result)
        {
            return envelope.Result;
        }

        foreach (var name in new[] { "truncated", "next" })
        {
            if (raw[name] is { } value && result[name] is null)
            {
                // DeepClone: a JsonNode already has the envelope as its parent, and assigning it
                // a second one throws.
                result[name] = value.DeepClone();
            }
        }

        return result;
    }

    /// <summary>Names the file a picture went to, on stderr so it stays out of the JSON.</summary>
    private void ReportWritten(string? path)
    {
        if (path is not null)
        {
            Err.WriteLine($"image written to {path}");
        }
    }

    /// <summary>The <c>message</c> of a running job or a 202 envelope, or null for anything else.</summary>
    public static string? RunningMessage(JsonNode? result)
    {
        if (result is not JsonObject body)
        {
            return null;
        }

        var state = body["state"] is JsonValue s && s.TryGetValue<string>(out var stateText) ? stateText : null;
        var status = body["status"] is JsonValue t && t.TryGetValue<string>(out var statusText) ? statusText : null;

        if (state != "running" && status != "running")
        {
            return null;
        }

        return body["message"] is JsonValue m && m.TryGetValue<string>(out var message) && message.Length > 0 ? message : null;
    }

    /// <summary>Whether a running notice is about a dialog that stays until someone answers it.</summary>
    /// <remarks>The sentence is the package's own, from MainThreadWatch.RunningNotice.</remarks>
    public static bool NeedsAnswer(string notice) =>
        notice.Contains("Nothing proceeds until it is answered", StringComparison.Ordinal);

    private void ReportRunning(Envelope envelope)
    {
        var message = RunningMessage(envelope.Result);

        if (message is not null)
        {
            Err.WriteLine(message);
        }
    }

    public void ReportError(string? code, string message)
    {
        Err.WriteLine(string.IsNullOrEmpty(code) ? $"error: {message}" : $"error [{code}]: {message}");
    }

    /// <summary>
    /// Names a newer release once, from what is already on disk.
    /// </summary>
    /// <remarks>
    /// Read from the cache and never fetched. A whole `call` finishes in about twenty
    /// milliseconds, and asking GitHub carries a five-second timeout: a check on the way out of
    /// every command would be the slowest thing the command did, on the runs where it is slowest
    /// already. Only `doctor` and `update` go and look, and every other command answers with what
    /// those two left behind. An empty cache says nothing.
    /// </remarks>
    public void ReportNewRelease()
    {
        var tag = ReleaseCheck.KnownTag(ReleaseCachePath);

        if (tag is null || !ReleaseCheck.IsNewer(tag, Program.Version()))
        {
            return;
        }

        var install = CliInstall.Read(ExecutablePath);

        if (install.ReplacesItself)
        {
            Err.WriteLine(
                $"{tag} is out and this is {Program.Version()}. "
                + "'isuzu-unity-cli update' installs it and lines the Unity package up with it.");
            return;
        }

        Err.WriteLine($"{tag} is out and this is {Program.Version()}. Update this CLI with: {install.UpdateCommand}");

        if (CliInstall.Delay(install.Channel) is { } delay)
        {
            Err.WriteLine(delay);
        }

        Err.WriteLine("Then 'isuzu-unity-cli update' lines the Unity package up with it.");
    }
}
