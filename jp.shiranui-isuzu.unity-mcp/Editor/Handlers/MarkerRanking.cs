using System;
using System.Collections.Generic;
using System.Linq;

using Newtonsoft.Json.Linq;

using Unity.Profiling;
using Unity.Profiling.LowLevel;
using Unity.Profiling.LowLevel.Unsafe;

using UnityEditor;
using UnityEditor.Profiling;

using UnityEditorInternal;

using UnityEngine;

namespace UnityMCP.Editor.Handlers
{
    /// <summary>
    /// Records a window of frames with the Profiler and ranks the markers in it, for a caller who
    /// does not know the names to ask for.
    /// </summary>
    internal sealed class MarkerRanking : IDisposable
    {
        /// <summary>Markers a thread sits in while it has nothing to do. On the main thread a wait is a finding; on a worker it is idling.</summary>
        private static readonly HashSet<string> WorkerIdle = new(StringComparer.Ordinal)
        {
            "Idle", "Semaphore.WaitForSignal",
        };

        /// <summary>
        /// Starts of the markers issued for every draw or dispatch. Unity holds 8192 GPU timestamps,
        /// two for each marker across the frames still being read, and throws all of them away when
        /// they run out, so timing these would cost a large scene the times of its passes.
        /// </summary>
        private static readonly string[] PerDraw =
        {
            "Graphics.Draw", "RenderLoop", "RenderingCommandBuffer.", "Compute.Dispatch", "BatchRenderer.",
        };

        /// <summary>What a GPU time is named with, where a CPU time has its thread.</summary>
        public const string GpuPrefix = "GPU/";

        /// <summary>
        /// Once a second the Editor closes the files that asynchronous reads left open, and waits for
        /// the reads under way. A player never does, however long it makes a frame here.
        /// </summary>
        public const string FileClosing = "AsyncReadManager.ForceCloseFiles";

        /// <summary>Longer than Windows lets the GPU work on one submission before it resets the device.</summary>
        private const long MaxGpuNanoseconds = 2_000_000_000;

        private const int MaxTicksPerFrame = 4;

        private readonly int frames;
        private readonly bool wasEnabled;
        private readonly bool wasProfilingEditor;
        private readonly int firstFrame;
        private readonly int startedAt = Time.frameCount;
        private readonly List<(string Name, ProfilerRecorder Recorder)> gpu = new();
        private ProfilerRecorder aside;
        private bool recording;

        /// <param name="aside">A marker to time in each frame by itself, even where the Profiler leaves the Editor's out; may be null.</param>
        public MarkerRanking(int frames, string aside = null)
        {
            this.frames = frames;
            this.wasEnabled = ProfilerDriver.enabled;
            this.wasProfilingEditor = ProfilerDriver.profileEditor;

            // Outside play mode the only frames there are belong to the Editor, and without this
            // each of them is a single opaque sample.
            ProfilerDriver.profileEditor = !EditorApplication.isPlaying;
            this.firstFrame = ProfilerDriver.lastFrameIndex + 1;
            ProfilerDriver.enabled = true;
            this.recording = true;

            var handles = new List<ProfilerRecorderHandle>();
            ProfilerRecorderHandle.GetAvailable(handles);

            foreach (var handle in handles)
            {
                var description = ProfilerRecorderHandle.GetDescription(handle);

                if ((description.Flags & MarkerFlags.SampleGPU) != 0 && !IsPerDraw(description.Name))
                {
                    var recorder = new ProfilerRecorder(handle, frames * MaxTicksPerFrame,
                        ProfilerRecorderOptions.Default | ProfilerRecorderOptions.GpuRecorder);
                    recorder.Start();
                    this.gpu.Add((description.Name, recorder));
                }

                if (aside != null && description.Name == aside && !this.aside.Valid)
                {
                    // Without wrapping around, the frames that pass while the Profiler catches up push nothing out.
                    this.aside = new ProfilerRecorder(handle, frames, ProfilerRecorderOptions.SumAllSamplesInFrame);
                    this.aside.Start();
                }
            }
        }

        /// <summary>
        /// Frames that can be read so far. The Profiler takes them in on a thread of its own, so it
        /// is behind the frames that ran, and further behind the shorter they are.
        /// </summary>
        public int Recorded => Math.Max(0, ProfilerDriver.lastFrameIndex - this.firstFrame + 1);

        /// <summary>Stops recording and ranks what was recorded.</summary>
        public JObject Read(int limit)
        {
            var threads = this.Tally(out var mainThread, out var frameMs);
            var frames = frameMs.Count;
            var result = new JObject { ["frames"] = frames };

            if (frames > 0)
            {
                result["mainThreadBySelf"] = threads[mainThread].Top(limit, frames, bySelf: true, skip: IsProfilers);
                result["mainThreadByTotal"] = threads[mainThread].Top(limit, frames, bySelf: false, skip: IsProfilers);
                result["otherThreadsBySelf"] = OtherThreads(threads, mainThread, limit, frames);
            }

            result["gpu"] = this.Gpu(limit);
            return result;
        }

        /// <summary>Stops recording and returns the cost of every marker, for a comparison with another lap.</summary>
        /// <param name="gpuWaits">When the measurement itself waited for the GPU; see <see cref="GpuPace.Waits"/>.</param>
        public Lap ReadLap(IReadOnlyList<(long Start, long End)> gpuWaits)
        {
            var threads = this.Tally(out var mainThread, out var frameMs);
            var lap = new Lap();
            lap.FrameMs.AddRange(frameMs);
            lap.AsideMs = this.AsideTimes(frameMs.Count);

            if (frameMs.Count > 0)
            {
                var first = Math.Max(this.firstFrame, ProfilerDriver.firstFrameIndex);
                lap.MainThread = MainThreadTime.Read(first, first + frameMs.Count - 1, gpuWaits);
            }

            foreach (var (thread, tally) in threads)
            {
                if (frameMs.Count == 0 || thread == "Profiler")
                {
                    continue;
                }

                foreach (var (marker, self, total, calls) in tally.PerFrame(frameMs.Count))
                {
                    if (!IsProfilers(marker) && (thread == mainThread || !WorkerIdle.Contains(marker)))
                    {
                        lap.Markers[$"{thread}/{marker}"] = new Cost(self, total, calls);
                    }
                }
            }

            foreach (var (name, average, _) in this.GpuTimes())
            {
                lap.Markers[GpuPrefix + name] = new Cost(average, average, 0);
            }

            return lap;
        }

        /// <summary>The marker timed by itself, for each recorded frame, or null when the two cannot be matched.</summary>
        /// <remarks>A recorder and the Profiler that start together both have the next frame first.</remarks>
        private double[] AsideTimes(int recorded)
        {
            if (!this.aside.Valid || recorded < this.frames || this.aside.Count < this.frames)
            {
                return null;
            }

            var times = new double[this.frames];

            for (var i = 0; i < times.Length; i++)
            {
                times[i] = this.aside.GetSample(i).Value / 1_000_000.0;
            }

            return times;
        }

        /// <summary>Adds up the samples of the frames that were asked for, by thread.</summary>
        private Dictionary<string, SampleTally> Tally(out string mainThread, out List<double> frameMs)
        {
            this.StopRecording();

            var threads = new Dictionary<string, SampleTally>(StringComparer.Ordinal);
            var names = new Dictionary<int, string>();
            mainThread = null;
            frameMs = new List<double>();

            // Frames keep coming while the Profiler catches up, and they are not part of what was measured.
            var last = Math.Min(ProfilerDriver.lastFrameIndex, this.firstFrame + this.frames - 1);

            for (var frame = Math.Max(this.firstFrame, ProfilerDriver.firstFrameIndex); frame >= 0 && frame <= last; frame++)
            {
                for (var thread = 0; ; thread++)
                {
                    using var view = ProfilerDriver.GetRawFrameDataView(frame, thread);

                    if (view == null || !view.valid)
                    {
                        break;
                    }

                    // Workers of one pool share the work between them, so which of them ran a job says nothing.
                    var key = string.IsNullOrEmpty(view.threadGroupName) ? view.threadName : view.threadGroupName;

                    if (thread == 0)
                    {
                        mainThread = key;
                        frameMs.Add(view.frameTimeNs / 1_000_000.0);
                    }

                    if (!threads.TryGetValue(key, out var tally))
                    {
                        tally = new SampleTally();
                        threads.Add(key, tally);
                    }

                    tally.Add(view.sampleCount, i => NameOf(view, i, names), view.GetSampleTimeNs, view.GetSampleChildrenCount);
                }
            }

            return threads;
        }

        public void Dispose()
        {
            this.StopRecording();

            foreach (var (_, recorder) in this.gpu)
            {
                recorder.Dispose();
            }

            this.gpu.Clear();
            this.aside.Dispose();
        }

        /// <summary>Whether the Profiler itself spent the time, which it does only while it records.</summary>
        private static bool IsProfilers(string marker) => marker.StartsWith("Profiler", StringComparison.Ordinal);

        internal static string NameOf(RawFrameDataView view, int sample, Dictionary<int, string> names)
        {
            var id = view.GetSampleMarkerId(sample);

            if (!names.TryGetValue(id, out var name))
            {
                name = view.GetMarkerName(id);
                names.Add(id, name);
            }

            return name;
        }

        private static JArray OtherThreads(Dictionary<string, SampleTally> threads, string mainThread, int limit, int frames)
        {
            var rows = new List<JObject>();

            foreach (var (thread, tally) in threads)
            {
                if (thread == mainThread || thread == "Profiler")
                {
                    continue;
                }

                foreach (var row in tally.Top(limit, frames, bySelf: true, skip: marker => WorkerIdle.Contains(marker) || IsProfilers(marker)).OfType<JObject>())
                {
                    row.AddFirst(new JProperty("thread", thread));
                    rows.Add(row);
                }
            }

            return new JArray(rows.OrderByDescending(row => (double)row["selfMs"]).Take(limit).Cast<object>().ToArray());
        }

        private List<(string Name, double Average, double Worst)> GpuTimes()
        {
            var rows = new List<(string Name, double Average, double Worst)>();

            foreach (var (name, recorder) in this.gpu)
            {
                if (!recorder.Valid || recorder.Count == 0)
                {
                    continue;
                }

                var samples = new long[recorder.Count];

                for (var i = 0; i < samples.Length; i++)
                {
                    samples[i] = recorder.GetSample(i).Value;
                }

                var (average, worst) = GpuCost(samples, Time.frameCount - this.startedAt);

                if (worst > 0)
                {
                    rows.Add((name, average, worst));
                }
            }

            return rows;
        }

        /// <summary>
        /// Milliseconds a frame spent on the GPU. The Editor can close more than one GPU frame for a
        /// frame of the game, and all but one of them are empty.
        /// </summary>
        /// <param name="elapsedFrames">Frames of the game the samples were taken over.</param>
        internal static (double Average, double Worst) GpuCost(IReadOnlyCollection<long> samples, int elapsedFrames)
        {
            var valid = samples.Where(IsGpuTime).ToList();

            if (valid.Count == 0)
            {
                return default;
            }

            var ticksPerFrame = elapsedFrames > 0
                ? Math.Clamp((int)Math.Round((double)samples.Count / elapsedFrames), 1, MaxTicksPerFrame)
                : 1;
            return (valid.Sum() * ticksPerFrame / 1_000_000.0 / valid.Count, valid.Max() / 1_000_000.0);
        }

        internal static bool IsPerDraw(string marker) =>
            PerDraw.Any(start => marker.StartsWith(start, StringComparison.Ordinal));

        /// <summary>Whether a sample can be a time at all: one read before the GPU wrote it may be an absolute clock.</summary>
        internal static bool IsGpuTime(long nanoseconds) => nanoseconds is >= 0 and <= MaxGpuNanoseconds;

        private JArray Gpu(int limit)
        {
            return new JArray(this.GpuTimes()
                .OrderByDescending(row => row.Average)
                .Take(limit)
                .Select(row => (object)new JObject
                {
                    ["marker"] = row.Name,
                    ["totalMs"] = Math.Round(row.Average, 3),
                    ["worstMs"] = Math.Round(row.Worst, 3),
                })
                .ToArray());
        }

        private void StopRecording()
        {
            if (!this.recording)
            {
                return;
            }

            this.recording = false;
            ProfilerDriver.enabled = this.wasEnabled;
            ProfilerDriver.profileEditor = this.wasProfilingEditor;
        }

        /// <summary>What one marker costs in an average frame.</summary>
        internal readonly struct Cost
        {
            public Cost(double selfMs, double totalMs, double calls)
            {
                this.SelfMs = selfMs;
                this.TotalMs = totalMs;
                this.Calls = calls;
            }

            public double SelfMs { get; }

            public double TotalMs { get; }

            public double Calls { get; }
        }

        /// <summary>One recorded window: the length of each frame, and the cost of each "thread/marker".</summary>
        internal sealed class Lap
        {
            public List<double> FrameMs { get; } = new();

            /// <summary>The marker timed by itself, one value for each of <see cref="FrameMs"/>, or null.</summary>
            public double[] AsideMs { get; set; }

            /// <summary>What the main thread spent the frames on, or null when none was recorded.</summary>
            public MainThreadTime MainThread { get; set; }

            /// <summary>When each step was called, on the clock of the Profiler.</summary>
            public IReadOnlyList<long> Steps { get; set; } = Array.Empty<long>();

            /// <summary>See <see cref="HostLoad.ReferenceMs"/>.</summary>
            public double ReferenceMs { get; set; }

            /// <summary>See <see cref="HostLoad.OtherCores"/>.</summary>
            public double? OtherCores { get; set; }

            /// <summary>See <see cref="HostLoad.GpuMemory"/>.</summary>
            public GpuMemory? GpuMemory { get; set; }

            /// <summary>See <see cref="LoggedErrors.Count"/>.</summary>
            public int Errors { get; set; }

            /// <summary>See <see cref="LoggedErrors.Messages"/>.</summary>
            public IReadOnlyDictionary<string, int> ErrorMessages { get; set; } = new Dictionary<string, int>();

            public Dictionary<string, Cost> Markers { get; } = new(StringComparer.Ordinal);
        }
    }
}
