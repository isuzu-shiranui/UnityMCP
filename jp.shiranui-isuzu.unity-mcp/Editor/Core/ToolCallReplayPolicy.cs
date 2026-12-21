namespace UnityMCP.Editor.Core
{
    // Shared with the CLI so an interrupted execution cannot be classified as unstarted work.
    internal static class ToolCallReplayPolicy
    {
        public const string InterruptedCode = "execution_interrupted";

        public static bool CanReplay(string errorCode, bool hasJob)
        {
            return !hasJob && (errorCode == "server_stopped"
                || errorCode == "ECONNREFUSED" || errorCode == "ECONNTIMEOUT");
        }
    }
}
