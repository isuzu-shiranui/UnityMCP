using System.Diagnostics;
using System.Threading;

using UnityEditor;

using UnityEngine;

namespace UnityMCP.Editor.Core
{
    /// <summary>
    /// Keeps a headless Editor from spinning while it has nothing to do.
    /// </summary>
    /// <remarks>
    /// A batchmode Editor runs its loop without any pause: idle, it keeps more than one core busy,
    /// and play mode runs at thousands of frames a second. The loop is held to the rate below, and
    /// a queued call ends the pause at once.
    /// </remarks>
    internal static class HeadlessPacer
    {
        internal const int FrameMs = 16;

        private static readonly AutoResetEvent Wake = new(false);
        private static readonly Stopwatch SinceFrame = Stopwatch.StartNew();
        private static bool hooked;

        /// <summary>Starts pacing. Main thread only.</summary>
        public static void Start()
        {
            if (hooked)
            {
                return;
            }

            hooked = true;
            EditorApplication.update += Tick;
        }

        /// <summary>Ends the current pause. Safe from any thread, and does nothing when not pacing.</summary>
        public static void Signal() => Wake.Set();

        /// <summary>How long this frame may rest, in milliseconds.</summary>
        internal static int Rest(bool busy, long elapsedMs) =>
            busy || elapsedMs >= FrameMs ? 0 : FrameMs - (int)elapsedMs;

        private static void Tick()
        {
            // A fixed capture step means every frame is being recorded, and the real time between
            // them does not matter.
            var busy = FrameSequencer.ActiveCount > 0
                || SnippetExecution.ActiveCount > 0
                || Time.captureDeltaTime > 0f;
            var rest = Rest(busy, SinceFrame.ElapsedMilliseconds);

            if (rest > 0)
            {
                Wake.WaitOne(rest);
            }

            SinceFrame.Restart();
        }
    }
}
