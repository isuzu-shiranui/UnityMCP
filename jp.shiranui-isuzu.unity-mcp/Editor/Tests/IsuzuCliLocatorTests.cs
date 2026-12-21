using System;
using System.Collections.Generic;
using System.IO;

using NUnit.Framework;

using UnityMCP.Editor.Settings;

namespace UnityMCP.Editor.Tests
{
    /// <summary>
    /// Where the Settings window looks for the CLI. An Editor started before winget put its folder
    /// of links on PATH does not find that folder on its own PATH.
    /// </summary>
    [TestFixture]
    internal sealed class IsuzuCliLocatorTests
    {
        /// <summary>
        /// Register reads the CLI's two output streams together. Read one after the other, a CLI
        /// that fills the second while the first is still open waits for the Editor, and the Editor
        /// waits for it.
        /// </summary>
        [Test]
        public void SetupReadsBothStreamsAndReportsAFailingExit()
        {
            if (Path.DirectorySeparatorChar != '\\')
            {
                Assert.Ignore("The fixture process is PowerShell.");
            }

            var start = new System.Diagnostics.ProcessStartInfo
            {
                FileName = "powershell.exe",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            start.ArgumentList.Add("-NoProfile");
            start.ArgumentList.Add("-Command");
            start.ArgumentList.Add("[Console]::Error.Write(('e' * 100000)); [Console]::Out.Write('finished'); exit 7");

            var report = McpSettingsProvider.RunSetupProcess(start, 10000);

            Assert.That(report.Wait(15000), Is.True, "The setup run never settled.");
            Assert.That(report.Result, Does.Contain("exited with code 7").And.Contain("finished"));
        }

        private static readonly string Root = Path.GetTempPath();

        private static Func<string, string> Variables(Dictionary<string, string> values)
        {
            return name => values.TryGetValue(name, out var value) ? value : null;
        }

        [Test]
        public void PathComesFirstThenWingetsFoldersThenTheInstallScriptsFolder()
        {
            var bin = Path.Combine(Root, "bin");
            var local = Path.Combine(Root, "Local");
            var programFiles = Path.Combine(Root, "Program Files");
            var package = IsuzuCliLocator.WingetPackageFolder;

            var candidates = IsuzuCliLocator.Candidates(Variables(new Dictionary<string, string>
            {
                ["PATH"] = bin,
                ["LOCALAPPDATA"] = local,
                ["ProgramFiles"] = programFiles,
            }), isWindows: true);

            Assert.That(candidates, Is.EqualTo(new[]
            {
                Path.Combine(bin, "isuzu-unity-cli.exe"),
                Path.Combine(local, "Microsoft", "WinGet", "Links", "isuzu-unity-cli.exe"),
                Path.Combine(programFiles, "WinGet", "Links", "isuzu-unity-cli.exe"),
                Path.Combine(local, "Microsoft", "WinGet", "Packages", package, "isuzu-unity-cli.exe"),
                Path.Combine(programFiles, "WinGet", "Packages", package, "isuzu-unity-cli.exe"),
                Path.Combine(local, "Programs", "isuzu-unity-cli", "isuzu-unity-cli.exe"),
            }));
        }

        [Test]
        public void APathEntryInDoubleQuotesNamesTheFolderInside()
        {
            var bin = Path.Combine(Root, "quoted bin");

            var candidates = IsuzuCliLocator.Candidates(
                Variables(new Dictionary<string, string> { ["PATH"] = "\"" + bin + "\"" }),
                isWindows: true);

            Assert.That(candidates, Is.EqualTo(new[] { Path.Combine(bin, "isuzu-unity-cli.exe") }));
        }

        [Test]
        public void AnEntryThatIsNotAPathDoesNotStopTheSearch()
        {
            var bin = Path.Combine(Root, "bin");

            var candidates = IsuzuCliLocator.Candidates(
                Variables(new Dictionary<string, string> { ["PATH"] = "a|<b>" + Path.PathSeparator + bin }),
                isWindows: true);

            Assert.That(candidates, Does.Contain(Path.Combine(bin, "isuzu-unity-cli.exe")));
        }

        [Test]
        public void AVariableThatIsNotSetAddsNoRelativePath()
        {
            var candidates = IsuzuCliLocator.Candidates(
                Variables(new Dictionary<string, string> { ["PATH"] = string.Empty, ["LOCALAPPDATA"] = string.Empty }),
                isWindows: true);

            Assert.That(candidates, Is.Empty);
        }

        [Test]
        public void OutsideWindowsOnlyTheInstallScriptsFolderIsAdded()
        {
            var home = Path.Combine(Root, "home");

            var candidates = IsuzuCliLocator.Candidates(
                Variables(new Dictionary<string, string> { ["HOME"] = home }),
                isWindows: false);

            Assert.That(candidates, Is.EqualTo(new[] { Path.Combine(home, ".local", "bin", "isuzu-unity-cli") }));
        }

        /// <summary>
        /// A failed winget is not followed by the script, which would install a second copy beside
        /// one winget already has.
        /// </summary>
        [Test]
        public void WithWingetTheCommandIsWingetAlone()
        {
            Assert.That(IsuzuCliLocator.InstallCommand(isWindows: true, wingetPresent: true),
                Is.EqualTo(IsuzuCliLocator.WingetInstallCommand));
            Assert.That(IsuzuCliLocator.InstallCommand(isWindows: true, wingetPresent: false),
                Is.EqualTo(IsuzuCliLocator.ScriptInstallCommand(isWindows: true)));
        }

        /// <summary>
        /// winget.exe is an app execution alias, a reparse point with no contents. This checks that
        /// the Editor's runtime reports it the way a directory listing does, on a machine with winget
        /// and on one without.
        /// </summary>
        [Test]
        public void WingetPresenceMatchesTheDirectoryListing()
        {
            var alias = IsuzuCliLocator.WingetAliasPath(Environment.GetEnvironmentVariable);

            if (Path.DirectorySeparatorChar != '\\' || alias == null)
            {
                Assert.That(IsuzuCliLocator.WingetPresent(), Is.False);
                return;
            }

            var directory = Path.GetDirectoryName(alias);
            var listed = Directory.Exists(directory)
                && Directory.GetFiles(directory, "winget.exe").Length > 0;

            Assert.That(IsuzuCliLocator.WingetPresent(), Is.EqualTo(listed));
        }
    }
}
