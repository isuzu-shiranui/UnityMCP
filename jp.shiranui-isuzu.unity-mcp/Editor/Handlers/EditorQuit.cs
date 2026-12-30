using System.Collections.Generic;
using System.Linq;

using Newtonsoft.Json.Linq;

using UnityEditor;
using UnityEditor.SceneManagement;

using UnityEngine;
using UnityEngine.SceneManagement;

using UnityMCP.Editor.Core;

namespace UnityMCP.Editor.Handlers
{
    /// <summary>
    /// Closes the Editor, unless something would be lost.
    /// </summary>
    /// <remarks>
    /// <c>EditorApplication.Exit</c> asks nothing. It writes modified assets to disk on the way out,
    /// and drops unsaved scenes, prefab edits and window contents.
    /// </remarks>
    internal static class EditorQuit
    {
        /// <summary>Where the test runner tools, which live in another assembly, mirror the last run.</summary>
        internal const string TestRunStateKey = "UnityMCP.LastTestRun";

        /// <summary>Long enough for the reply to leave before the server stops.</summary>
        private const double ReplySeconds = 0.25;

        private const string SequenceLabel = "editor_quit";

        public static JObject Request(bool discard)
        {
            RefuseToLose(discard);

            // Asking again while the first request waits out its delay does not start a second one.
            if (!FrameSequencer.IsRunning(SequenceLabel))
            {
                FrameSequencer.Run(Exit(discard), SequenceLabel);
            }

            return new JObject { ["closing"] = true };
        }

        private static void RefuseToLose(bool discard)
        {
            if (discard)
            {
                return;
            }

            var held = InProgress().Concat(UnsavedWork()).ToArray();

            if (held.Length > 0)
            {
                throw new McpToolException(
                    "conflict",
                    $"The Editor was not closed: {string.Join("; ", held)}. Save or stop these first, or pass "
                    + "'discard' to close anyway and lose them.",
                    409);
            }
        }

        private static IEnumerable<string> InProgress()
        {
            // Unsaved scene edits made before play mode are not reported while it runs.
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                yield return "it is in play mode";
            }

            if (IsTestRunActive(SessionState.GetString(TestRunStateKey, string.Empty)))
            {
                yield return "a test run is in progress";
            }
        }

        internal static bool IsTestRunActive(string snapshot)
        {
            try
            {
                return snapshot.Length > 0 && (string)JObject.Parse(snapshot)["status"] == "running";
            }
            catch (Newtonsoft.Json.JsonException)
            {
                return false;
            }
        }

        /// <summary>What closing would throw away.</summary>
        internal static IEnumerable<string> UnsavedWork()
        {
            for (var i = 0; i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);

                if (scene.isDirty)
                {
                    yield return $"unsaved changes in scene '{(string.IsNullOrEmpty(scene.path) ? "Untitled" : scene.path)}'";
                }
            }

            var stage = PrefabStageUtility.GetCurrentPrefabStage();

            if (stage != null && stage.scene.isDirty)
            {
                yield return $"unsaved changes in prefab '{stage.assetPath}'";
            }

            foreach (var window in UnityEngine.Resources.FindObjectsOfTypeAll<EditorWindow>())
            {
                if (window.hasUnsavedChanges)
                {
                    yield return $"unsaved changes in window '{window.titleContent.text}'";
                }
            }
        }

        private static IEnumerator<FrameStep> Exit(bool discard)
        {
            var due = EditorApplication.timeSinceStartup + ReplySeconds;

            while (EditorApplication.timeSinceStartup < due)
            {
                yield return FrameStep.Wait();
            }

            // Other requests ran during the delay. The reply has gone, so a refusal here is logged, and
            // a caller that asks again gets it.
            try
            {
                RefuseToLose(discard);
            }
            catch (McpToolException refusal)
            {
                Debug.LogWarning($"[UnityMCP] {refusal.Message}");
                throw;
            }

            EditorApplication.Exit(0);
            yield return FrameStep.Done(new JObject { ["closing"] = true });
        }
    }
}
