using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

using UnityEditor;
using UnityEngine;

using UnityMCP.Editor.Core;

namespace UnityMCP.Editor.Settings
{
    /// <summary>
    /// Preferences > Unity MCP: what still has to be done to reach a working setup, the
    /// connection details an MCP client needs, and the settings behind them.
    /// </summary>
    internal sealed class McpSettingsProvider : SettingsProvider
    {
        private static readonly string[] SnippetLabels =
        {
            "Claude Code (command)",
            "Cursor / Claude Code .mcp.json",
            "Codex config.toml",
            "Gemini CLI settings.json",
            "VS Code .vscode/mcp.json",
            "Claude Desktop (stdio bridge)",
        };

        private const string SettingsFoldoutKey = "UnityMCP.Preferences.Settings";
        private const string HelpFoldoutKey = "UnityMCP.Preferences.Help";

        private const string GuideUrlEnglish = "https://unity-mcp.shiranui-isuzu.dev/en/";
        private const string GuideUrlJapanese = "https://unity-mcp.shiranui-isuzu.dev/";
        private const string GuideUrlVietnamese = "https://unity-mcp.shiranui-isuzu.dev/vi/";
        private const string RepositoryUrl = "https://github.com/isuzu-shiranui/UnityMCP";
        private const string TroubleshootingUrlEnglish = RepositoryUrl + "/blob/main/docs/en/troubleshooting.md";
        private const string TroubleshootingUrlJapanese = RepositoryUrl + "/blob/main/docs/troubleshooting.md";

        /// <summary>Width of the label column, wide enough for the Japanese labels as well.</summary>
        private const float LabelWidth = 140f;

        private UnityEditor.Editor editor;
        private McpHttpServer mcpServer;
        private GUIStyle headerStyle;
        private GUIStyle snippetStyle;
        private int snippetIndex;
        private bool showSnippet;
        private string cliPath;
        private bool cliLooked;
        private bool wingetPresent;
        private List<string> registeredIn;
        private bool registrationLooked;
        private string registerReport;
        private static Task<string> registrationTask;

        // EditorStyles はドメインリロード直後の OnActivate では未初期化で NullReferenceException になり、
        // SettingsWindow が選択復元を無限再帰してエディタが固まる。GUI リソースは OnGUI 内で遅延初期化する。
        private GUIStyle HeaderStyle => this.headerStyle ??= new GUIStyle(EditorStyles.boldLabel)
        {
            fontSize = 14,
            margin = new RectOffset(0, 0, 10, 5)
        };

        private GUIStyle SnippetStyle => this.snippetStyle ??= new GUIStyle(EditorStyles.textArea)
        {
            wordWrap = false,
            font = Font.CreateDynamicFontFromOSFont(new[] { "Consolas", "Menlo", "DejaVu Sans Mono" }, 11),
        };

        [SettingsProvider]
        public static SettingsProvider CreateMcpSettingsProvider()
        {
            var provider = new McpSettingsProvider("Preferences/Unity MCP", SettingsScope.User)
            {
                keywords = GetSearchKeywordsFromSerializedObject(new SerializedObject(McpSettings.instance))
            };
            return provider;
        }

        public McpSettingsProvider(string path, SettingsScope scopes, IEnumerable<string> keywords = null)
            : base(path, scopes, keywords)
        {
        }

        public override void OnActivate(string searchContext, UnityEngine.UIElements.VisualElement rootElement)
        {
            var settings = McpSettings.instance;
            settings.hideFlags = HideFlags.HideAndDontSave & ~HideFlags.NotEditable;
            UnityEditor.Editor.CreateCachedEditor(settings, null, ref this.editor);
            this.cliLooked = false;
        }

        public override void OnGUI(string searchContext)
        {
            if (registrationTask != null && registrationTask.IsCompleted)
            {
                this.registerReport = McpEditorText.Tr(registrationTask.GetAwaiter().GetResult());
                registrationTask = null;
                this.registrationLooked = false;
            }

            // The server is recreated on every domain reload, so the reference is refreshed
            // rather than captured once in the constructor.
            McpServiceManager.Instance.TryGetService(out this.mcpServer);

            EditorGUI.BeginChangeCheck();

            this.DrawSetupSection();
            EditorGUILayout.Space(10);

            this.DrawConnectionSection();
            EditorGUILayout.Space(10);

            this.DrawSettingsSection();
            this.DrawHelpSection();

            if (EditorGUI.EndChangeCheck())
            {
                McpSettings.instance.Save();
            }
        }

        /// <summary>
        /// What is done and what is not, in the order it has to happen. A client registration
        /// cannot be detected from inside the Editor, so it is stated as the remaining step
        /// rather than shown with a mark that would have to be guessed.
        /// </summary>
        private void DrawSetupSection()
        {
            GUILayout.Label(McpEditorText.Tr("Setup"), this.HeaderStyle);

            this.DrawServerRow();
            this.DrawCliRow();
            this.DrawRegistrationRow();

            if (this.registerReport != null)
            {
                EditorGUILayout.HelpBox(this.registerReport, MessageType.None);
            }

            if (this.mcpServer != null && this.mcpServer.IsRunning && this.mcpServer.PortMismatch)
            {
                EditorGUILayout.HelpBox(
                    string.Format(
                        McpEditorText.Tr("Port {0} was busy, so this Editor is on {1}. Clients configured for the usual URL cannot reach it. Close whatever holds the port, or pin an HTTP Port in Settings and register the clients again."),
                        this.mcpServer.PreferredPort,
                        this.mcpServer.BoundPort),
                    MessageType.Warning);
            }

            this.DrawReleaseRow();

            EditorGUILayout.LabelField(
                $"{Application.productName} · {Application.unityVersion} · {McpHttpServer.ProtocolVersion}"
                + (this.mcpServer != null && this.mcpServer.IsRunning
                    ? " · " + this.mcpServer.ConnectedSince.ToString("HH:mm:ss")
                    : string.Empty),
                EditorStyles.miniLabel);
        }

        /// <summary>
        /// Names a newer release, when the CLI has found one.
        /// </summary>
        /// <remarks>
        /// Read from the file the CLI leaves behind, so this page stays something that shows what
        /// is on the machine rather than something that reaches out from it. A machine where the
        /// CLI has never run has nothing to read, and says nothing.
        /// </remarks>
        private void DrawReleaseRow()
        {
            var tag = ReleaseNotice.Tag();

            if (tag == null || !ReleaseNotice.IsNewer(tag, McpHttpServer.ProtocolVersion))
            {
                return;
            }

            EditorGUILayout.HelpBox(
                string.Format(
                    McpEditorText.Tr("{0} is out and this package is {1}. Run 'isuzu-unity-cli update' to install it and bring this project's package up with it."),
                    tag,
                    McpHttpServer.ProtocolVersion),
                MessageType.Info);
        }

        private void DrawServerRow()
        {
            if (this.mcpServer == null)
            {
                if (this.DrawCheckRow(false, McpEditorText.Tr("Server not initialized"), McpEditorText.Tr("Initialize")))
                {
                    this.mcpServer = new McpHttpServer();
                    McpServiceManager.Instance.RegisterService(this.mcpServer);
                }

                return;
            }

            if (this.mcpServer.IsRunning)
            {
                var label = string.Format(McpEditorText.Tr("Listening on port {0}"), this.mcpServer.BoundPort);

                if (this.DrawCheckRow(true, label, McpEditorText.Tr("Stop")))
                {
                    this.mcpServer.Stop();
                }

                return;
            }

            if (this.DrawCheckRow(false, McpEditorText.Tr("Server stopped"), McpEditorText.Tr("Start")))
            {
                this.mcpServer.Start();
            }
        }

        private void DrawCliRow()
        {
            if (!this.cliLooked)
            {
                this.cliLooked = true;
                this.cliPath = IsuzuCliLocator.TryFind(out var found) ? found : null;
                this.wingetPresent = IsuzuCliLocator.WingetPresent();
            }

            if (this.cliPath != null)
            {
                if (this.DrawCheckRow(true, McpEditorText.Tr("isuzu-unity-cli found") + "  " + this.cliPath, McpEditorText.Tr("Refresh")))
                {
                    this.cliLooked = false;
                }

                return;
            }

            var isWindows = Application.platform == RuntimePlatform.WindowsEditor;
            var useWinget = isWindows && this.wingetPresent;
            var installCommand = IsuzuCliLocator.InstallCommand(isWindows, this.wingetPresent);

            EditorGUILayout.BeginHorizontal();
            GUILayout.Label("✗", GUILayout.Width(16));
            GUILayout.Label(McpEditorText.Tr("isuzu-unity-cli not found on PATH"));
            GUILayout.FlexibleSpace();

            if (GUILayout.Button(McpEditorText.Tr("Install"), GUILayout.Width(90)))
            {
                OpenInstallTerminal(useWinget);
                this.cliLooked = false;
            }

            if (GUILayout.Button(McpEditorText.Tr("Copy command"), GUILayout.Width(130)))
            {
                EditorGUIUtility.systemCopyBuffer = installCommand;
            }

            // The install runs in a terminal of its own, and nothing tells this window when it
            // finishes. Without this the row keeps saying the CLI is missing until Preferences is
            // closed and opened again, and pressing Install a second time installs it again.
            if (GUILayout.Button(McpEditorText.Tr("Refresh"), GUILayout.Width(90)))
            {
                this.cliLooked = false;
            }

            EditorGUILayout.EndHorizontal();

            var help = McpEditorText.Tr("Command-line agents need the CLI. MCP clients reach the endpoint below without it.")
                + "\n" + installCommand;

            if (useWinget)
            {
                help += "\n" + McpEditorText.Tr("Without winget:") + " " + IsuzuCliLocator.ScriptInstallCommand(isWindows);
            }

            EditorGUILayout.HelpBox(help, MessageType.None);
        }

        /// <summary>
        /// The last step: is a client on this machine pointed at this Editor, and if not, do it.
        /// </summary>
        /// <remarks>
        /// Until this row the checklist stopped at "the CLI exists" and left the step that
        /// actually connects something to a sentence telling the reader to go and run it
        /// elsewhere. Nothing on the page said whether it had been done.
        /// </remarks>
        private void DrawRegistrationRow()
        {
            if (registrationTask != null)
            {
                EditorGUILayout.LabelField(McpEditorText.Tr("setup --mcp is running..."));
                this.Repaint();
                return;
            }
            var url = this.mcpServer != null && this.mcpServer.IsRunning ? this.mcpServer.McpUrl : null;

            if (string.IsNullOrEmpty(url))
            {
                return;
            }

            if (!this.registrationLooked)
            {
                this.registrationLooked = true;
                this.registeredIn = McpClientRegistration.Registered(
                    url, ProjectRoot(), Application.productName);
            }

            if (this.registeredIn.Count > 0)
            {
                var label = string.Format(
                    McpEditorText.Tr("Registered in {0} client configuration(s)"), this.registeredIn.Count);

                if (this.DrawCheckRow(true, label, McpEditorText.Tr("Refresh")))
                {
                    this.registrationLooked = false;
                    this.registerReport = string.Join("\n", this.registeredIn);
                }

                return;
            }

            // Without the CLI the row can still say what is missing, which is the part the page
            // never said. Registering needs the CLI, so that button waits for it.
            if (this.cliPath == null)
            {
                this.DrawCheckRow(false, McpEditorText.Tr("No MCP client points at this Editor"), string.Empty);
                return;
            }

            if (this.DrawCheckRow(
                    false, McpEditorText.Tr("No MCP client points at this Editor"), McpEditorText.Tr("Register")))
            {
                if (registrationTask != null) return;
                this.registerReport = McpEditorText.Tr("setup --mcp is running...");
                registrationTask = RunSetup(this.cliPath, ProjectRoot());
                this.registrationLooked = false;
            }
        }

        /// <summary>The Unity project folder, which is the parent of Assets.</summary>
        private static string ProjectRoot()
        {
            var assets = Application.dataPath;
            var parent = Directory.GetParent(assets);
            return parent == null ? string.Empty : parent.FullName;
        }

        /// <summary>Runs the CLI's own registration and returns what it said.</summary>
        /// <remarks>
        /// The CLI is asked to do this rather than the Editor writing the files itself: it already
        /// knows every client's format, where each configuration lives and how to leave the rest
        /// of the file alone, and two implementations of that would drift.
        /// </remarks>
        private static Task<string> RunSetup(string cli, string projectRoot)
        {
            try
            {
                var start = new ProcessStartInfo
                {
                    FileName = cli,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                    WorkingDirectory = projectRoot.Length > 0 ? projectRoot : Path.GetTempPath(),
                };

                start.ArgumentList.Add("setup");
                start.ArgumentList.Add("--mcp");

                return RunSetupProcess(start);
            }
            catch (Exception e)
            {
                return Task.FromResult($"Could not run {cli}: {e.Message}");
            }
        }

        internal static Task<string> RunSetupProcess(ProcessStartInfo start, int timeoutMs = 30000) => Task.Run(async () =>
        {
            try
            {
                var deadline = Task.Delay(timeoutMs);
                using (var process = Process.Start(start))
                {
                    var output = process.StandardOutput.ReadToEndAsync();
                    var error = process.StandardError.ReadToEndAsync();
                    var exited = Task.Run(() => process.WaitForExit(timeoutMs));
                    var complete = Task.WhenAll(output, error, exited);
                    if (await Task.WhenAny(complete, deadline).ConfigureAwait(false) != complete
                        || !await exited.ConfigureAwait(false))
                    {
                        try { process.Kill(); } catch (Exception) { }
                        return "setup --mcp timed out. Registration may be incomplete; refresh before retrying.";
                    }
                    await complete.ConfigureAwait(false);
                    var said = (output.Result + error.Result).Trim();
                    return process.ExitCode != 0
                        ? $"setup --mcp exited with code {process.ExitCode}.\n{said}"
                        : said.Length > 0 ? said : "setup --mcp finished without saying anything.";
                }
            }
            catch (Exception e)
            {
                return $"Could not run {start.FileName}: {e.Message}";
            }
        });
        /// <summary>One checklist row. Returns true on the frame its button is pressed.</summary>
        private bool DrawCheckRow(bool done, string label, string button)
        {
            EditorGUILayout.BeginHorizontal();
            GUILayout.Label(done ? "✓" : "✗", GUILayout.Width(16));
            GUILayout.Label(label);
            GUILayout.FlexibleSpace();

            // An empty label means the row has nothing to offer yet, and a blank button would
            // read as one that does nothing.
            var pressed = button.Length > 0 && GUILayout.Button(button, GUILayout.Width(90));

            EditorGUILayout.EndHorizontal();
            return pressed;
        }

        private void DrawConnectionSection()
        {
            GUILayout.Label(McpEditorText.Tr("Connection"), this.HeaderStyle);

            if (this.mcpServer == null || !this.mcpServer.IsRunning)
            {
                EditorGUILayout.HelpBox(McpEditorText.Tr("Start the server to see the connection details."), MessageType.Info);
                return;
            }

            var url = this.mcpServer.McpUrl;

            EditorGUILayout.BeginHorizontal();
            GUILayout.Label(McpEditorText.Tr("MCP URL"), GUILayout.Width(LabelWidth));
            EditorGUILayout.SelectableLabel(url, EditorStyles.textField, GUILayout.Height(EditorGUIUtility.singleLineHeight));
            if (GUILayout.Button(McpEditorText.Tr("Copy"), GUILayout.Width(70)))
            {
                EditorGUIUtility.systemCopyBuffer = url;
            }
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.BeginHorizontal();
            GUILayout.Label(McpEditorText.Tr("Bearer token"), GUILayout.Width(LabelWidth));
            GUILayout.Label("••••••••", EditorStyles.miniLabel);
            GUILayout.FlexibleSpace();
            if (GUILayout.Button(McpEditorText.Tr("Copy"), GUILayout.Width(70)))
            {
                EditorGUIUtility.systemCopyBuffer = this.mcpServer.Token;
            }
            if (GUILayout.Button(McpEditorText.Tr("Regenerate"), GUILayout.Width(100)))
            {
                if (EditorUtility.DisplayDialog(
                        McpEditorText.Tr("Regenerate token"),
                        McpEditorText.Tr("Every MCP client registered with the current token stops working until it is registered again with isuzu-unity-cli setup --mcp. Continue?"),
                        McpEditorText.Tr("Regenerate"),
                        McpEditorText.Tr("Cancel")))
                {
                    this.mcpServer.RegenerateToken();
                }
            }
            EditorGUILayout.EndHorizontal();

            this.DrawToolGroups();

            EditorGUILayout.BeginHorizontal();
            GUILayout.Label(McpEditorText.Tr("Configuration for"), GUILayout.Width(LabelWidth));
            this.snippetIndex = EditorGUILayout.Popup(this.snippetIndex, SnippetLabels);
            if (GUILayout.Button(McpEditorText.Tr(this.showSnippet ? "Hide" : "Show"), GUILayout.Width(70)))
            {
                this.showSnippet = !this.showSnippet;
            }
            if (GUILayout.Button(McpEditorText.Tr("Copy"), GUILayout.Width(70)))
            {
                EditorGUIUtility.systemCopyBuffer = this.Snippet();
            }
            EditorGUILayout.EndHorizontal();

            if (this.showSnippet)
            {
                EditorGUILayout.TextArea(this.Snippet(), this.SnippetStyle);
            }

            EditorGUILayout.HelpBox(
                string.Format(
                    McpEditorText.Tr("The descriptor and token files under {0} are credentials. Anything that can read them can run code in this Editor."),
                    McpInstanceDescriptor.StateRoot),
                MessageType.Info);
        }

        /// <summary>Lets the reader choose which groups a generated configuration asks for.</summary>
        /// <remarks>
        /// The endpoint has taken <c>?group=</c> all along and nothing wrote it, so every client
        /// loaded all of the tools. The count beside the field is the point of the control: the
        /// number is what the client pays on every request for the rest of the conversation.
        /// </remarks>
        private void DrawToolGroups()
        {
            var settings = McpSettings.instance;
            var chosen = McpToolGroups.Parse(settings.toolGroups, out _);

            EditorGUILayout.BeginHorizontal();
            GUILayout.Label(McpEditorText.Tr("Tool groups"), GUILayout.Width(LabelWidth));

            var mask = 0;
            for (var i = 0; i < McpToolGroups.Known.Length; i++)
            {
                if (chosen.Contains(McpToolGroups.Known[i]))
                {
                    mask |= 1 << i;
                }
            }

            var picked = EditorGUILayout.MaskField(mask, McpToolGroups.Known);

            if (picked != mask)
            {
                var names = new List<string>();
                for (var i = 0; i < McpToolGroups.Known.Length; i++)
                {
                    if ((picked & (1 << i)) != 0)
                    {
                        names.Add(McpToolGroups.Known[i]);
                    }
                }

                // Everything selected is the same set as nothing selected, and the shorter URL
                // is the one to hand out.
                settings.toolGroups = names.Count == McpToolGroups.Known.Length
                    ? string.Empty
                    : string.Join(",", names);
                settings.Save();
            }

            GUILayout.Label(
                string.Format(McpEditorText.Tr("{0} tools"), this.ToolCount()),
                EditorStyles.miniLabel,
                GUILayout.Width(70));
            EditorGUILayout.EndHorizontal();

            if (string.IsNullOrEmpty(settings.toolGroups))
            {
                EditorGUILayout.HelpBox(
                    McpEditorText.Tr("Every tool is offered. A client pays for each one's description on every request, so narrow this to the groups the client actually needs."),
                    MessageType.None);
            }
        }

        /// <summary>How many tools the current selection offers.</summary>
        private int ToolCount()
        {
            var groups = McpToolGroups.Parse(McpSettings.instance.toolGroups, out _);

            try
            {
                return ToolCatalog.Build().Select(groups.Count == 0 ? null : groups).Count();
            }
            catch (Exception)
            {
                // Building the catalog runs the definition loader, and a broken definition file
                // is the reader's problem to fix elsewhere rather than a reason for this row to
                // throw while the window draws.
                return 0;
            }
        }

        /// <summary>The MCP URL with the chosen groups on it.</summary>
        private string NarrowedUrl()
        {
            var groups = McpSettings.instance.toolGroups;

            return string.IsNullOrEmpty(groups)
                ? this.mcpServer.McpUrl
                : this.mcpServer.McpUrl + "?group=" + Uri.EscapeDataString(groups);
        }

        private string Snippet()
        {
            var url = this.NarrowedUrl();
            var token = this.mcpServer.Token;

            switch (this.snippetIndex)
            {
                case 0: return McpClientConfigSnippets.ClaudeCodeCommand(url, token);
                case 1: return McpClientConfigSnippets.CursorJson(url, token);
                case 2: return McpClientConfigSnippets.CodexToml(url, token);
                case 3: return McpClientConfigSnippets.GeminiJson(url, token);
                case 4: return McpClientConfigSnippets.VsCodeJson(url, token);
                default:
                    return McpClientConfigSnippets.ClaudeDesktopJson(
                        this.cliPath ?? IsuzuCliLocator.ExecutableName,
                        Application.productName);
            }
        }

        private void DrawSettingsSection()
        {
            var open = EditorPrefs.GetBool(SettingsFoldoutKey, false);
            var next = EditorGUILayout.Foldout(open, McpEditorText.Tr("Settings"), true, EditorStyles.foldoutHeader);

            if (next != open)
            {
                EditorPrefs.SetBool(SettingsFoldoutKey, next);
            }

            if (!next)
            {
                return;
            }

            var settings = McpSettings.instance;
            EditorGUI.indentLevel++;

            var previousWidth = EditorGUIUtility.labelWidth;
            EditorGUIUtility.labelWidth = LabelWidth + 40f;

            settings.httpPort = EditorGUILayout.IntField(
                McpEditorText.Content(
                    "HTTP Port",
                    "0 derives a stable port from the project path, which is what MCP client configuration relies on. Set a positive port only to resolve a collision; clients then have to be registered again."),
                settings.httpPort);

            if (settings.httpPort != 0 && (settings.httpPort < 1024 || settings.httpPort > 65535))
            {
                EditorGUILayout.HelpBox(
                    string.Format(McpEditorText.Tr("A port must be 0, or between 1024 and 65535. The server cannot bind {0}."), settings.httpPort),
                    MessageType.Error);
            }

            settings.autoStartOnLaunch = EditorGUILayout.Toggle(
                McpEditorText.Content("Auto-start on launch", "Start the server when the Editor opens this project."),
                settings.autoStartOnLaunch);

            settings.syncWaitMs = EditorGUILayout.IntField(
                McpEditorText.Content(
                    "Sync wait (ms)",
                    "How long a request waits for its main-thread work before the server answers with a job id instead. The server does not go below 250 ms."),
                settings.syncWaitMs);

            if (settings.syncWaitMs < 250)
            {
                EditorGUILayout.HelpBox(McpEditorText.Tr("The server uses 250 ms, which is its floor."), MessageType.Info);
            }

            settings.detailedLogs = EditorGUILayout.Toggle(
                McpEditorText.Content(
                    "Detailed logs",
                    "Write every request and each start and stop step to the Console. Those lines come back to the agent through console_read_logs. Warnings and errors are written either way."),
                settings.detailedLogs);

            var keepTicking = EditorGUILayout.Toggle(
                McpEditorText.Content(
                    "Keep Editor awake",
                    "Without focus the Editor runs its main loop about every 100 ms, so calls that need it wait. The server wakes the loop while requests are queued. Turning this on keeps it awake for the whole session instead, at the cost of idle CPU."),
                settings.keepEditorAwake);

            if (keepTicking != settings.keepEditorAwake)
            {
                settings.keepEditorAwake = keepTicking;
                if (this.mcpServer != null)
                {
                    this.mcpServer.KeepEditorAwake = keepTicking;
                }
            }

            settings.uiLanguage = EditorGUILayout.Popup(
                McpEditorText.Content("Language", "The language of this page. Tool descriptions and CLI output stay in English."),
                settings.uiLanguage,
                new[] { McpEditorText.Tr("Follow the Editor"), "English", "日本語", "Tiếng Việt" });

            EditorGUIUtility.labelWidth = previousWidth;
            EditorGUI.indentLevel--;

            EditorGUILayout.HelpBox(
                McpEditorText.Tr("These settings live in Unity's preferences folder and are shared by every project on this machine."),
                MessageType.None);
        }

        private void DrawHelpSection()
        {
            var open = EditorPrefs.GetBool(HelpFoldoutKey, false);
            var next = EditorGUILayout.Foldout(open, McpEditorText.Tr("Help"), true, EditorStyles.foldoutHeader);

            if (next != open)
            {
                EditorPrefs.SetBool(HelpFoldoutKey, next);
            }

            if (!next)
            {
                return;
            }

            var japanese = McpEditorText.Resolve() == SystemLanguage.Japanese;
            var vietnamese = McpEditorText.Resolve() == SystemLanguage.Vietnamese;

            EditorGUI.indentLevel++;
            DrawLink(McpEditorText.Tr("Getting started"), vietnamese ? GuideUrlVietnamese : japanese ? GuideUrlJapanese : GuideUrlEnglish);
            DrawLink(McpEditorText.Tr("Documentation"), vietnamese ? RepositoryUrl + "/blob/main/README.vi.md" : RepositoryUrl);
            DrawLink(McpEditorText.Tr("Troubleshooting"), japanese ? TroubleshootingUrlJapanese : TroubleshootingUrlEnglish);
            EditorGUI.indentLevel--;
        }

        private static void DrawLink(string label, string url)
        {
            var rect = EditorGUI.IndentedRect(EditorGUILayout.GetControlRect());

            if (EditorGUI.LinkButton(rect, label))
            {
                Application.OpenURL(url);
            }
        }

        /// <summary>
        /// Runs the install in a terminal the user can see, so a failure is readable rather than
        /// swallowed by a hidden process.
        /// </summary>
        private static void OpenInstallTerminal(bool useWinget)
        {
            try
            {
                if (useWinget)
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = "powershell.exe",
                        Arguments = $"-NoExit -Command \"{IsuzuCliLocator.WingetInstallCommand}\"",
                        UseShellExecute = true,
                    });
                }
                else if (Application.platform == RuntimePlatform.WindowsEditor)
                {
                    // Security software refuses to create a process whose command line downloads
                    // and runs a script in one expression, and the refusal arrives as an access
                    // denied from Process.Start rather than anything the terminal could show.
                    // Fetching the script here and handing the terminal a path avoids that shape,
                    // and leaves the script on disk to read when an install fails.
                    var script = Path.Combine(Path.GetTempPath(), "isuzu-unity-cli-install.ps1");

                    using (var client = new System.Net.WebClient())
                    {
                        client.DownloadFile(IsuzuCliLocator.InstallScriptUrlWindows, script);
                    }

                    Process.Start(new ProcessStartInfo
                    {
                        FileName = "powershell.exe",
                        Arguments = $"-NoExit -ExecutionPolicy Bypass -File \"{script}\"",
                        UseShellExecute = true,
                    });
                }
                else if (Application.platform == RuntimePlatform.OSXEditor)
                {
                    var script = $"curl -fsSL {IsuzuCliLocator.InstallScriptUrlUnix} | sh";
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = "osascript",
                        Arguments = $"-e 'tell application \"Terminal\" to do script \"{script}\"' -e 'tell application \"Terminal\" to activate'",
                        UseShellExecute = false,
                    });
                }
                else
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = "x-terminal-emulator",
                        Arguments = $"-e sh -c \"curl -fsSL {IsuzuCliLocator.InstallScriptUrlUnix} | sh; exec sh\"",
                        UseShellExecute = false,
                    });
                }
            }
            catch (System.Exception e)
            {
                var command = IsuzuCliLocator.InstallCommand(Application.platform == RuntimePlatform.WindowsEditor, useWinget);
                UnityEngine.Debug.LogError($"[Unity MCP] Could not open a terminal: {e.Message}. Run this yourself: {command}");
            }
        }
    }
}
