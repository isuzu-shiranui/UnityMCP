using System;
using System.Collections.Generic;

using Unity.Profiling.LowLevel.Unsafe;

using UnityEngine;
using UnityEngine.Rendering;

namespace UnityMCP.Editor.Handlers
{
    /// <summary>
    /// Keeps the GPU at most one frame behind while GPU times are recorded without a window.
    /// </summary>
    /// <remarks>
    /// Unity reads a GPU time a fixed number of frames after the marker, and Direct3D 12 does not
    /// check that the GPU has written it. Presenting to a window holds the CPU back far enough;
    /// batch mode never presents, so a slow GPU leaves zeros and times of other frames.
    /// </remarks>
    internal sealed class GpuPace : IDisposable
    {
        private readonly List<(long Start, long End)> waits = new();
        private readonly GraphicsBuffer probe;
        private AsyncGPUReadbackRequest previous;
        private bool pending;

        public GpuPace()
        {
            if (Application.isBatchMode && SystemInfo.supportsAsyncGPUReadback && SystemInfo.supportsComputeShaders)
            {
                this.probe = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, sizeof(int));
            }
        }

        /// <summary>When the main thread waited, in nanoseconds on the clock of the Profiler.</summary>
        /// <remarks>In play mode the Profiler shows the Editor as one sample, which hides these waits.</remarks>
        public IReadOnlyList<(long Start, long End)> Waits => this.waits;

        /// <summary>Called once a frame, before anything is drawn in it.</summary>
        public void Next()
        {
            if (this.probe == null)
            {
                return;
            }

            this.Finish();
            this.previous = AsyncGPUReadback.Request(this.probe);
            this.pending = true;
        }

        public void Dispose()
        {
            this.Finish();
            this.probe?.Dispose();
        }

        /// <summary>The time in nanoseconds on the clock of the Profiler.</summary>
        public static long Now()
        {
            var ratio = ProfilerUnsafeUtility.TimestampToNanosecondsConversionRatio;
            return (long)((decimal)ProfilerUnsafeUtility.Timestamp * ratio.Numerator / ratio.Denominator);
        }

        private void Finish()
        {
            if (this.pending)
            {
                var start = Now();
                this.previous.WaitForCompletion();
                this.waits.Add((start, Now()));
                this.pending = false;
            }
        }
    }
}
