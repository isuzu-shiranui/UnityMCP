using System;
using System.Collections.Generic;
using System.Linq;

using Newtonsoft.Json.Linq;

using UnityEditor.Profiling;

using UnityEditorInternal;

namespace UnityMCP.Editor.Handlers
{
    /// <summary>
    /// Splits the frames of the main thread into its own work and its waits, and each wait by which
    /// threads worked meanwhile, to tell what a frame would have to lose to become shorter.
    /// </summary>
    internal sealed class MainThreadTime
    {
        public const string Busy = "busyMs";
        public const string WaitRenderThread = "waitRenderThreadMs";
        public const string WaitJobs = "waitJobsMs";
        public const string WaitOtherThreads = "waitOtherThreadsMs";
        public const string WaitGpuOrOs = "waitGpuOrOsMs";
        public const string WaitBatchMode = "waitBatchModeMs";
        public const string Editor = "editorMs";
        public const string Profiler = "profilerMs";

        /// <summary>In the order they are reported. A frame is the sum of them.</summary>
        public static readonly string[] Parts =
        {
            Busy, WaitRenderThread, WaitJobs, WaitOtherThreads, WaitGpuOrOs, WaitBatchMode, Editor, Profiler,
        };

        /// <summary>Without a window Unity waits here for the render thread to finish the frame. A player does not.</summary>
        private const string BatchModeUpdate = "PostLateUpdate.BatchModeUpdate";

        /// <summary>The place of the waits the measurement itself adds.</summary>
        internal const string GpuPaceWait = "UnityMCP.WaitForGpu";

        /// <summary>
        /// Around everything the render thread does. It blocks for the GPU in here without a marker of
        /// its own, on behalf of <see cref="GpuPaceWait"/>.
        /// </summary>
        private const string RenderLoop = "RenderLoop";

        /// <summary>The group of the threads that read files.</summary>
        private const string Loading = "Loading";

        private const string EditorLoop = "EditorLoop";
        private const int ShownPlaces = 5;
        private const int ShownMeanwhile = 3;
        private const int PathLength = 4;

        /// <summary>The waits of each frame, by where they are.</summary>
        private readonly List<Dictionary<string, Place>> places = new();

        private readonly List<long> middles = new();

        /// <summary>What another thread is, as far as a wait of the main thread is concerned.</summary>
        internal enum Kind
        {
            Render,
            Job,
            Other,
        }

        /// <summary>Milliseconds of each part, one value for each frame.</summary>
        public Dictionary<string, List<double>> Frames { get; } =
            Parts.ToDictionary(part => part, _ => new List<double>(), StringComparer.Ordinal);

        /// <summary>Reads recorded frames.</summary>
        /// <param name="gpuWaits">When the measurement itself waited for the GPU; see <see cref="GpuPace.Waits"/>.</param>
        public static MainThreadTime Read(int first, int last, IReadOnlyList<(long Start, long End)> gpuWaits)
        {
            var result = new MainThreadTime();
            var names = new Dictionary<int, string>();
            var previous = new List<Track>();
            var current = Others(first, names);

            for (var frame = first; frame <= last; frame++)
            {
                var next = Others(frame + 1, names);
                using var view = ProfilerDriver.GetRawFrameDataView(frame, 0);

                if (view != null && view.valid)
                {
                    var start = (long)view.frameStartTimeNs;

                    // A sample of another thread is stored with the frame it ended in, and it can have begun in the one before.
                    result.Add(
                        start, start + (long)view.frameTimeNs, Leaves(view, names, paths: true),
                        previous.Concat(current).Concat(next).ToList(),
                        gpuWaits);
                }

                previous = current;
                current = next;
            }

            return result;
        }

        /// <summary>Adds one frame of the main thread.</summary>
        /// <param name="main">Innermost samples of the main thread, in order of time.</param>
        /// <param name="others">Innermost samples of every other thread, waits left out, each list in order of time.</param>
        /// <param name="gpuWaits">Times that count as waits whatever the main thread's samples say; those outside the frame are ignored.</param>
        internal void Add(
            long start, long end, IEnumerable<Span> main, IReadOnlyList<Track> others, IReadOnlyList<(long Start, long End)> gpuWaits)
        {
            var parts = Parts.ToDictionary(part => part, _ => 0d, StringComparer.Ordinal);
            this.places.Add(new Dictionary<string, Place>(StringComparer.Ordinal));
            this.middles.Add(start + (end - start) / 2);

            var paced = gpuWaits
                .Where(wait => wait.Start < end && wait.End > start)
                .Select(wait => (Start: Math.Max(wait.Start, start), End: Math.Min(wait.End, end)))
                .ToList();

            foreach (var (from, to) in paced)
            {
                this.AddWait(parts, new Span(from, to, GpuPaceWait, GpuPaceWait), from, to, others);
            }

            foreach (var (sample, from, to) in Outside(main, start, end, paced))
            {
                if (sample.Path != null)
                {
                    this.AddWait(parts, sample, from, to, others);
                }
                else if (sample.Name == EditorLoop)
                {
                    parts[Editor] += Milliseconds(to - from);
                }
                else if (IsProfilers(sample.Name))
                {
                    parts[Profiler] += Milliseconds(to - from);
                }
            }

            // Time without a marker is work that nobody marked.
            parts[Busy] = Math.Max(0, Milliseconds(end - start) - parts.Values.Sum());

            foreach (var (part, milliseconds) in parts)
            {
                this.Frames[part].Add(milliseconds);
            }
        }

        /// <summary>The longest waits and what other threads did meanwhile, averaged over the frames.</summary>
        public JArray Places() => Places(this.places);

        /// <summary>The longest frame: which one it was, what it was spent on, and its longest waits.</summary>
        /// <param name="steps">When each step was called. The Profiler's frames do not begin where the Editor's updates do.</param>
        public JObject Worst(IReadOnlyList<long> steps)
        {
            var worst = 0;
            var longest = -1d;

            for (var i = 0; i < this.places.Count; i++)
            {
                var length = Parts.Sum(part => this.Frames[part][i]);

                if (length > longest)
                {
                    worst = i;
                    longest = length;
                }
            }

            var middle = this.middles[worst];
            var result = new JObject { ["frame"] = Math.Max(0, steps.Count(step => step <= middle) - 1), ["ms"] = Math.Round(longest, 3) };

            foreach (var part in Parts)
            {
                result[part] = Math.Round(this.Frames[part][worst], 3);
            }

            result["waits"] = Places(new[] { this.places[worst] });
            return result;
        }

        /// <summary>Whether a marker spans time in which its thread waits.</summary>
        internal static bool IsWait(string marker) =>
            marker is "Idle" or "JobHandle.Complete"
            || marker.Contains("WaitFor", StringComparison.Ordinal)
            || marker.Contains("Semaphore", StringComparison.Ordinal)
            || marker.Contains("SyncJobFence", StringComparison.Ordinal);

        /// <summary>
        /// The time each sample of a thread was the innermost one, in order of time. A thread that
        /// waits can run a job meanwhile, and that counts as the job and not as the wait.
        /// </summary>
        /// <param name="count">Number of samples in depth-first order; the first is the thread itself and is left out.</param>
        /// <param name="descendants">Number of samples below the one at an index, at any depth.</param>
        /// <param name="paths">Whether to keep waits, with the markers around them, or to leave them out.</param>
        internal static List<Span> Leaves(
            int count, Func<int, string> name, Func<int, long> start, Func<int, long> duration, Func<int, int> descendants, bool paths)
        {
            var leaves = new List<Span>();
            var open = new List<(int Last, long End, string Name)>();
            var cursor = long.MinValue;

            void Emit(long to)
            {
                if (to <= cursor)
                {
                    return;
                }

                if (open.Count > 0)
                {
                    var marker = open[open.Count - 1].Name;
                    var waits = IsWait(marker);

                    if (paths || !waits)
                    {
                        leaves.Add(new Span(cursor, to, marker, waits ? PathOf(open) : null));
                    }
                }

                cursor = to;
            }

            void CloseBefore(int index)
            {
                while (open.Count > 0 && open[open.Count - 1].Last < index)
                {
                    Emit(open[open.Count - 1].End);
                    open.RemoveAt(open.Count - 1);
                }
            }

            for (var i = 1; i < count; i++)
            {
                CloseBefore(i);
                var from = start(i);
                Emit(from);
                open.Add((i + descendants(i), from + duration(i), name(i)));
            }

            CloseBefore(int.MaxValue);
            return leaves;
        }

        /// <summary>The samples within a frame, without the times in <paramref name="paced"/>.</summary>
        private static IEnumerable<(Span Sample, long From, long To)> Outside(
            IEnumerable<Span> samples, long start, long end, List<(long Start, long End)> paced)
        {
            foreach (var sample in samples)
            {
                var from = Math.Max(sample.Start, start);
                var to = Math.Min(sample.End, end);

                foreach (var wait in paced)
                {
                    if (wait.End <= from || wait.Start >= to)
                    {
                        continue;
                    }

                    if (wait.Start > from)
                    {
                        yield return (sample, from, wait.Start);
                    }

                    from = wait.End;
                }

                if (to > from)
                {
                    yield return (sample, from, to);
                }
            }
        }

        private static List<Span> Leaves(RawFrameDataView view, Dictionary<int, string> names, bool paths) =>
            Leaves(
                view.sampleCount, i => MarkerRanking.NameOf(view, i, names), i => (long)view.GetSampleStartTimeNs(i),
                i => (long)view.GetSampleTimeNs(i), view.GetSampleChildrenCountRecursive, paths);

        /// <summary>The threads a wait can be for. Sound is mixed at a pace of its own, whatever the frame does.</summary>
        private static List<Track> Others(int frame, Dictionary<int, string> names)
        {
            var tracks = new List<Track>();

            for (var thread = 1; ; thread++)
            {
                using var view = ProfilerDriver.GetRawFrameDataView(frame, thread);

                if (view == null || !view.valid)
                {
                    return tracks;
                }

                var group = string.IsNullOrEmpty(view.threadGroupName) ? view.threadName : view.threadGroupName;

                if (group is "Profiler" or "Audio")
                {
                    continue;
                }

                var kind = view.threadName.StartsWith("Render", StringComparison.Ordinal) ? Kind.Render
                    : group == "Job" ? Kind.Job
                    : Kind.Other;
                tracks.Add(new Track(kind, group, Leaves(view, names, paths: false)));
            }
        }

        private static string PathOf(List<(int Last, long End, string Name)> open)
        {
            var from = Math.Max(0, open.Count - PathLength);
            var path = string.Join(" > ", open.Skip(from).Select(sample => sample.Name));
            var inBatchMode = open.Any(sample => sample.Name == BatchModeUpdate);
            return inBatchMode && !path.Contains(BatchModeUpdate, StringComparison.Ordinal) ? $"{BatchModeUpdate} > ... > {path}" : path;
        }

        private static JArray Places(IReadOnlyCollection<Dictionary<string, Place>> frames)
        {
            var sums = new Dictionary<string, Place>(StringComparer.Ordinal);

            foreach (var (at, place) in frames.SelectMany(frame => frame))
            {
                if (!sums.TryGetValue(at, out var sum))
                {
                    sum = new Place();
                    sums.Add(at, sum);
                }

                sum.Time += place.Time;

                foreach (var (marker, time) in place.Meanwhile)
                {
                    sum.Meanwhile.TryGetValue(marker, out var before);
                    sum.Meanwhile[marker] = before + time;
                }
            }

            double PerFrame(long time) => Math.Round(Milliseconds(time) / Math.Max(1, frames.Count), 3);

            return new JArray(sums
                .OrderByDescending(pair => pair.Value.Time)
                .Take(ShownPlaces)
                .Select(pair => (object)new JObject
                {
                    ["at"] = pair.Key,
                    ["ms"] = PerFrame(pair.Value.Time),
                    ["meanwhile"] = new JArray(pair.Value.Meanwhile
                        .OrderByDescending(other => other.Value)
                        .Take(ShownMeanwhile)
                        .Select(other => (object)new JObject { ["marker"] = other.Key, ["ms"] = PerFrame(other.Value) })
                        .ToArray()),
                })
                .ToArray());
        }

        private static bool IsProfilers(string marker) => marker.StartsWith("Profiler", StringComparison.Ordinal);

        private static double Milliseconds(long nanoseconds) => nanoseconds / 1_000_000.0;

        private void AddWait(Dictionary<string, double> parts, Span wait, long from, long to, IReadOnlyList<Track> others)
        {
            var frame = this.places[this.places.Count - 1];

            if (!frame.TryGetValue(wait.Path, out var place))
            {
                place = new Place();
                frame.Add(wait.Path, place);
            }

            place.Time += to - from;
            var changes = new List<(long Time, Kind Kind, int Change)>();

            foreach (var track in others)
            {
                for (var i = track.FirstEndingAfter(from); i < track.Busy.Count && track.Busy[i].Start < to; i++)
                {
                    var busy = track.Busy[i];

                    if (IsProfilers(busy.Name) || (wait.Path == GpuPaceWait && busy.Name == RenderLoop))
                    {
                        continue;
                    }

                    var begins = Math.Max(busy.Start, from);
                    var ends = Math.Min(busy.End, to);

                    // The GPU does not wait for files, which are read all the time while a scene streams.
                    if (wait.Path != GpuPaceWait || track.Group != Loading)
                    {
                        changes.Add((begins, track.Kind, 1));
                        changes.Add((ends, track.Kind, -1));
                    }

                    var key = $"{track.Group}/{busy.Name}";
                    place.Meanwhile.TryGetValue(key, out var sum);
                    place.Meanwhile[key] = sum + ends - begins;
                }
            }

            if (wait.Path.Contains(BatchModeUpdate, StringComparison.Ordinal))
            {
                parts[WaitBatchMode] += Milliseconds(to - from);
                return;
            }

            changes.Sort((a, b) => a.Time.CompareTo(b.Time));
            var working = new int[3];
            var cursor = from;

            void Pass(long until)
            {
                var part = working[(int)Kind.Render] > 0 ? WaitRenderThread
                    : working[(int)Kind.Job] > 0 ? WaitJobs
                    : working[(int)Kind.Other] > 0 ? WaitOtherThreads
                    : WaitGpuOrOs;
                parts[part] += Milliseconds(until - cursor);
                cursor = until;
            }

            foreach (var (time, kind, change) in changes)
            {
                if (time > cursor)
                {
                    Pass(time);
                }

                working[(int)kind] += change;
            }

            Pass(to);
        }

        /// <summary>A stretch of time on one thread. <see cref="Path"/> is set for a wait only.</summary>
        internal readonly struct Span
        {
            public Span(long start, long end, string name, string path = null)
            {
                this.Start = start;
                this.End = end;
                this.Name = name;
                this.Path = path;
            }

            public long Start { get; }

            public long End { get; }

            public string Name { get; }

            public string Path { get; }
        }

        /// <summary>What another thread worked on.</summary>
        internal sealed class Track
        {
            public Track(Kind kind, string group, List<Span> busy)
            {
                this.Kind = kind;
                this.Group = group;
                this.Busy = busy;
            }

            public Kind Kind { get; }

            public string Group { get; }

            public List<Span> Busy { get; }

            public int FirstEndingAfter(long time)
            {
                var low = 0;
                var high = this.Busy.Count;

                while (low < high)
                {
                    var middle = (low + high) / 2;

                    if (this.Busy[middle].End <= time)
                    {
                        low = middle + 1;
                    }
                    else
                    {
                        high = middle;
                    }
                }

                return low;
            }
        }

        private sealed class Place
        {
            public long Time { get; set; }

            public Dictionary<string, long> Meanwhile { get; } = new(StringComparer.Ordinal);
        }
    }
}
