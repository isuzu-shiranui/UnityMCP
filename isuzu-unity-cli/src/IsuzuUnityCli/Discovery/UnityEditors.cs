using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using IsuzuUnityCli.Housekeeping;

namespace IsuzuUnityCli.Discovery;

/// <summary>Finds the Unity Editors the Hub installed or was told about, and starts one.</summary>
public static class UnityEditors
{
    /// <summary>Asks the package to start its server in batchmode, where it otherwise does not.</summary>
    public const string HeadlessArgument = "-unityMcpHeadless";

    /// <summary>The first release of the package that knows <see cref="HeadlessArgument"/>.</summary>
    private const string HeadlessSince = "4.6.0";

    /// <summary>The log of a headless Editor. The shared Editor.log belongs to whichever Editor started last.</summary>
    public static string HeadlessLog(string projectRoot) =>
        Path.Combine(projectRoot, "Logs", "isuzu-unity-cli-headless.log");

    /// <summary>Whether the project's package would start its server in a headless Editor.</summary>
    /// <remarks>
    /// An older package never does, and leaves an Editor without a window running unnoticed. A package
    /// that is a folder on this machine is read, because its version says nothing about a working copy.
    /// </remarks>
    public static bool AnswersHeadless(string projectRoot, PackageInstall.Install install)
    {
        var folder = install switch
        {
            { Channel: PackageChannel.Embedded } => install.Reference,
            { Channel: PackageChannel.Local, Reference: { } reference } =>
                Path.GetFullPath(reference["file:".Length..], Path.Combine(projectRoot, "Packages")),
            _ => null,
        };

        if (folder is null)
        {
            return install.Version is null || !ReleaseCheck.IsNewer(HeadlessSince, install.Version);
        }

        try
        {
            return File.ReadAllText(Path.Combine(folder, "Editor", "Core", "McpEditorInitializer.cs"))
                .Contains(HeadlessArgument, StringComparison.Ordinal);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // A local tarball, or a folder that cannot be read. Unity decides.
            return true;
        }
    }

    /// <summary>The version a project was last saved with, or null when it does not say.</summary>
    public static string? VersionOf(string projectRoot)
    {
        const string Key = "m_EditorVersion:";

        try
        {
            return File.ReadLines(Path.Combine(projectRoot, "ProjectSettings", "ProjectVersion.txt"))
                .Where(line => line.StartsWith(Key, StringComparison.Ordinal))
                .Select(line => line[Key.Length..].Trim())
                .FirstOrDefault(version => version.Length > 0);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Every installed Editor, by version. The first place that has a version wins.</summary>
    public static IReadOnlyDictionary<string, string> Installed()
    {
        var found = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var root in InstallRoots().Where(Directory.Exists))
        {
            foreach (var folder in Directory.EnumerateDirectories(root))
            {
                if (Executable(folder) is { } executable)
                {
                    found.TryAdd(Path.GetFileName(folder), executable);
                }
            }
        }

        foreach (var executable in Located().Where(File.Exists))
        {
            // Read as <version>/Editor/Unity.exe. An Editor added by hand from a folder of another
            // name does not carry its version in the path and is listed under that name.
            var folder = Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(executable)));

            if (!string.IsNullOrEmpty(folder))
            {
                found.TryAdd(folder, executable);
            }
        }

        return found;
    }

    /// <summary>Whether an Editor holds the project open, server or not.</summary>
    /// <remarks>Unity keeps this file open for as long as it runs and leaves it behind after a crash.</remarks>
    public static bool HoldsOpen(string projectRoot)
    {
        var path = Path.Combine(projectRoot, "Temp", "UnityLockfile");

        if (!File.Exists(path))
        {
            return false;
        }

        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return false;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    /// <summary>Starts the Editor so that it outlives this process, and returns its process id.</summary>
    /// <remarks>
    /// The Editor must not inherit stdout. A caller that reads this command through a pipe waits
    /// until every holder of the pipe is gone, which would be when Unity closes.
    /// </remarks>
    public static int Start(string executable, string projectRoot, bool headless, IReadOnlyList<string> extra)
    {
        var arguments = new List<string> { "-projectPath", projectRoot };

        if (headless)
        {
            var log = HeadlessLog(projectRoot);
            Directory.CreateDirectory(Path.GetDirectoryName(log)!);
            arguments.AddRange(["-batchmode", HeadlessArgument, "-logFile", log]);
        }

        arguments.AddRange(extra);

        if (OperatingSystem.IsWindows())
        {
            // Only the shell route starts a process without handing it this one's handles.
            var info = new ProcessStartInfo(executable) { UseShellExecute = true };
            arguments.ForEach(info.ArgumentList.Add);
            using var editor = Process.Start(info);
            return editor?.Id ?? 0;
        }

        var shell = new ProcessStartInfo("/bin/sh") { RedirectStandardOutput = true };
        shell.ArgumentList.Add("-c");
        shell.ArgumentList.Add("nohup \"$0\" \"$@\" >/dev/null 2>&1 </dev/null & echo $!");
        shell.ArgumentList.Add(executable);
        arguments.ForEach(shell.ArgumentList.Add);
        using var launcher = Process.Start(shell);
        return int.TryParse(launcher?.StandardOutput.ReadLine(), out var pid) ? pid : 0;
    }

    private static string? Executable(string versionFolder)
    {
        var path = OperatingSystem.IsWindows() ? Path.Combine(versionFolder, "Editor", "Unity.exe")
            : OperatingSystem.IsMacOS() ? Path.Combine(versionFolder, "Unity.app", "Contents", "MacOS", "Unity")
            : Path.Combine(versionFolder, "Editor", "Unity");

        return File.Exists(path) ? path : null;
    }

    private static IEnumerable<string> InstallRoots()
    {
        // The folder chosen in the Hub, stored as one JSON string and empty until it is changed.
        if (HubJson("secondaryInstallPath.json") is JsonValue value
            && value.TryGetValue<string>(out var chosen) && chosen.Length > 0)
        {
            yield return chosen;
        }

        if (OperatingSystem.IsWindows())
        {
            yield return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Unity", "Hub", "Editor");
        }
        else if (OperatingSystem.IsMacOS())
        {
            yield return "/Applications/Unity/Hub/Editor";
        }
        else
        {
            yield return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Unity", "Hub", "Editor");
        }
    }

    /// <summary>Editors added to the Hub by hand.</summary>
    private static IEnumerable<string> Located() =>
        HubJson("editors-v2.json") is { } editors ? Strings(editors).Where(Path.IsPathFullyQualified) : [];

    private static IEnumerable<string> Strings(JsonNode? node) => node switch
    {
        JsonObject body => body.SelectMany(pair => Strings(pair.Value)),
        JsonArray items => items.SelectMany(Strings),
        JsonValue value when value.TryGetValue<string>(out var text) => [text],
        _ => [],
    };

    private static JsonNode? HubJson(string name)
    {
        // %APPDATA%, ~/Library/Application Support and ~/.config, which is where the Hub writes.
        var path = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "UnityHub", name);

        try
        {
            return File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path)) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }
}
