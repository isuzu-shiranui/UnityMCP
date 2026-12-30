using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

using UnityEngine;

namespace UnityMCP.Editor.Handlers
{
    /// <summary>
    /// What the computer itself was like during a lap, to tell a slower change from a slower computer.
    /// </summary>
    internal sealed class HostLoad
    {
        private const int ReferenceRuns = 5;
        private const int ReferenceSteps = 1_000_000;

        private readonly Stopwatch watch = Stopwatch.StartNew();
        private readonly long others;
        private readonly GpuMemory? gpuMemory = Handlers.GpuMemory.Read();

        /// <summary>Starts to count what other programs use.</summary>
        public HostLoad()
        {
            this.others = OtherProcessorTicks();
        }

        /// <summary>
        /// How many cores the other programs kept busy since the start, or null where the system does
        /// not tell. Shader compilers and asset import workers of Unity are programs of their own.
        /// </summary>
        public double? OtherCores()
        {
            var now = OtherProcessorTicks();
            return this.others < 0 || now < 0
                ? null
                : Math.Max(0, (now - this.others) / (double)Math.Max(1, this.watch.Elapsed.Ticks));
        }

        /// <summary>The memory of the graphics card at the start or now, whichever left less room, or null where the system does not tell.</summary>
        public GpuMemory? GpuMemory()
        {
            var now = Handlers.GpuMemory.Read();
            return this.gpuMemory?.Filled > now?.Filled ? this.gpuMemory : now;
        }

        /// <summary>
        /// Milliseconds a fixed calculation takes on this thread. The fastest of a few runs, so that it
        /// shows the speed of the processor and not an interruption.
        /// </summary>
        public static double ReferenceMs()
        {
            var fastest = double.MaxValue;
            var value = 1u;

            for (var run = 0; run < ReferenceRuns; run++)
            {
                var start = Stopwatch.GetTimestamp();

                for (var i = 0; i < ReferenceSteps; i++)
                {
                    value ^= value << 13;
                    value ^= value >> 17;
                    value ^= value << 5;
                }

                fastest = Math.Min(fastest, (Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency);
            }

            // The generator never reaches 0. Using the result keeps the compiler from dropping the loop.
            return value == 0 ? 0 : fastest;
        }

        /// <summary>Processor time of everything but this process, in units of 100 ns, or -1.</summary>
        private static long OtherProcessorTicks()
        {
            if (Application.platform != RuntimePlatform.WindowsEditor || !GetSystemTimes(out var idle, out var kernel, out var user))
            {
                return -1;
            }

            using var process = Process.GetCurrentProcess();

            // Kernel time includes the idle time.
            return kernel - idle + user - process.TotalProcessorTime.Ticks;
        }

        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
    }
}
