using IsuzuUnityCli.Commands;
using System.Text.Json.Nodes;
using IsuzuUnityCli.Agents;

namespace IsuzuUnityCli.Housekeeping;

/// <summary>
/// The Claude Desktop extension (isuzu-unity-cli.mcpb), which carries a CLI of its own.
/// </summary>
/// <remarks>
/// Claude Desktop unpacks an extension into <c>Claude Extensions/local.mcpb.&lt;author&gt;.&lt;name&gt;</c>
/// beside its configuration file and runs the binary from there. Nothing updates that copy:
/// Claude Desktop does not look for releases, and <c>update</c> moves only the CLI on PATH and the
/// packages, so after an update the extension talks to a newer package with the older CLI.
/// </remarks>
public static class DesktopExtension
{
    public const string FolderName = "local.mcpb.isuzu-shiranui.isuzu-unity-cli";

    public static string DownloadUrl(string tag) =>
        $"https://github.com/isuzu-shiranui/UnityMCP/releases/download/{tag}/isuzu-unity-cli.mcpb";

    /// <summary>Where Claude Desktop keeps the extension, whether or not it is installed.</summary>
    public static string? Directory()
    {
        var config = AgentCatalog.All().FirstOrDefault(agent => agent.Name == "claude-desktop")?.ConfigPath;
        var parent = config is null ? null : Path.GetDirectoryName(config);

        return parent is null ? null : Path.Combine(parent, "Claude Extensions", FolderName);
    }

    /// <summary>The version of the installed extension, or null when there is none.</summary>
    public static string? InstalledVersion()
    {
        var directory = Directory();

        if (directory is null)
        {
            return null;
        }

        try
        {
            return JsonNode.Parse(File.ReadAllText(Path.Combine(directory, "manifest.json")))?["version"]?.GetValue<string>();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// Tells how to replace the extension when it is older than <paramref name="tag"/>. Silent
    /// when it is not installed or already current.
    /// </summary>
    public static void ReportIfBehind(string tag, CommandContext context)
    {
        var installed = InstalledVersion();

        if (installed is null || !ReleaseCheck.IsNewer(tag, installed))
        {
            return;
        }

        context.Out.WriteLine();
        context.Out.WriteLine("Claude Desktop extension");
        context.Out.WriteLine($"  {installed} is installed, and nothing updates it. Download {DownloadUrl(tag)}");
        context.Out.WriteLine("  and open it to replace it; the project name you entered is kept.");
    }
}
