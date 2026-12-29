using System;
using System.Collections.Generic;
using System.Linq;

using Newtonsoft.Json.Linq;

using UnityEditor;
using UnityEditor.Profiling;

using UnityEditorInternal;

using UnityMCP.Editor.Core;

namespace UnityMCP.Editor.Handlers
{
    /// <summary>
    /// Records frames with the call stack of every managed allocation, and adds the allocations up
    /// by the methods that made them.
    /// </summary>
    internal sealed class AllocationRanking : IDisposable
    {
        /// <summary>The Profiler keeps 300 frames by default.</summary>
        public const int MaxFrames = 300;

        public const int MaxTop = 50;

        /// <summary>A string or a growing list is allocated inside the class library, so one method is not enough to tell whose it is.</summary>
        private const int ShownCallers = 4;

        private const int ShownMarkers = 4;

        private const double MaxLagSeconds = 10;

        /// <summary>
        /// The name of a method that was compiled during the recording reaches the Profiler some
        /// frames after the samples; read too early, the allocation goes to the method's caller.
        /// </summary>
        private const int FramesForNames = 10;

        private readonly int frames;
        private int firstFrame;
        private readonly bool wasEnabled;
        private readonly bool wasProfilingEditor;
        private readonly ProfilerMemoryRecordMode recordedStacks;
        private readonly Dictionary<string, Site> sites = new(StringComparer.Ordinal);
        private readonly Dictionary<string, Collection> collections = new(StringComparer.Ordinal);
        private readonly Dictionary<ulong, string> methods = new();
        private readonly List<ulong> stack = new();
        private readonly List<string> callers = new();
        private bool recording;

        private AllocationRanking(int frames)
        {
            this.frames = frames;
            this.wasEnabled = ProfilerDriver.enabled;
            this.wasProfilingEditor = ProfilerDriver.profileEditor;
            this.recordedStacks = ProfilerDriver.memoryRecordMode;
            this.recording = true;
            ProfilerDriver.memoryRecordMode = ProfilerMemoryRecordMode.GCAlloc;
            ProfilerDriver.profileEditor = !EditorApplication.isPlaying;
            ProfilerDriver.enabled = true;
        }

        private int Recorded => ProfilerDriver.lastFrameIndex - this.firstFrame + 1;

        /// <summary>The steps of a recording. The last one carries the reply.</summary>
        /// <param name="step">Called before each frame with its number; may be null.</param>
        public static IEnumerator<FrameStep> Run(int frames, Action<int> step, int top)
        {
            using var ranking = new AllocationRanking(frames);

            // Recording begins with the frame after the one that enabled it.
            foreach (var wait in LapMeasurement.NextFrame())
            {
                yield return wait;
            }

            ranking.firstFrame = ProfilerDriver.lastFrameIndex + 1;

            for (var i = 0; i < frames; i++)
            {
                step?.Invoke(i);

                foreach (var wait in LapMeasurement.NextFrame())
                {
                    yield return wait;
                }
            }

            var givesUpAt = EditorApplication.timeSinceStartup + MaxLagSeconds;

            while (ranking.Recorded < frames && EditorApplication.timeSinceStartup < givesUpAt)
            {
                yield return FrameStep.Wait();
            }

            ranking.Dispose();

            for (var i = 0; i < FramesForNames; i++)
            {
                yield return FrameStep.Wait();
            }

            yield return FrameStep.Done(ranking.Read(top));
        }

        public void Dispose()
        {
            if (!this.recording)
            {
                return;
            }

            this.recording = false;
            ProfilerDriver.enabled = this.wasEnabled;
            ProfilerDriver.profileEditor = this.wasProfilingEditor;
            ProfilerDriver.memoryRecordMode = this.recordedStacks;
        }

        /// <summary>Adds one allocation up under the methods that made it.</summary>
        internal static void Add(Dictionary<string, Site> sites, string key, long bytes, int frame)
        {
            if (!sites.TryGetValue(key, out var site))
            {
                site = new Site();
                sites.Add(key, site);
            }

            site.Count++;
            site.Bytes += bytes;

            if (site.LastFrame != frame)
            {
                site.LastFrame = frame;
                site.Frames++;
            }
        }

        /// <summary>A method as C# writes it, from the Profiler's <c>Assembly.dll!Namespace::Type.Method()</c>.</summary>
        internal static string ShortName(string method) =>
            method.Substring(method.IndexOf('!') + 1).Replace("::", ".").TrimStart('.');

        internal static JArray Top(Dictionary<string, Site> sites, int limit, Func<Site, long> by)
        {
            return new JArray(sites
                .OrderByDescending(pair => by(pair.Value))
                .ThenBy(pair => pair.Key, StringComparer.Ordinal)
                .Take(limit)
                .Select(pair => (object)new JObject
                {
                    ["callers"] = pair.Key,
                    ["count"] = pair.Value.Count,
                    ["bytes"] = pair.Value.Bytes,
                    ["frames"] = pair.Value.Frames,
                })
                .ToArray());
        }

        /// <summary>The samples a sample is inside of, outermost first, without the thread itself.</summary>
        /// <param name="descendants">Number of samples below the sample at an index, which follow it directly.</param>
        internal static List<int> Enclosing(int sample, Func<int, int> descendants)
        {
            var enclosing = new List<int>();

            for (var i = 1; i < sample;)
            {
                var last = i + descendants(i);

                if (last >= sample)
                {
                    enclosing.Add(i);
                    i++;
                }
                else
                {
                    i = last + 1;
                }
            }

            return enclosing;
        }

        private JObject Read(int top)
        {
            var read = 0;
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

                    if (thread == 0)
                    {
                        read++;
                    }

                    this.Add(view, frame);
                }
            }

            var reply = new JObject
            {
                ["requestedFrames"] = this.frames,
                ["frames"] = read,
                ["playing"] = EditorApplication.isPlaying,
                ["count"] = this.sites.Values.Sum(site => site.Count),
                ["bytes"] = this.sites.Values.Sum(site => site.Bytes),
                ["collections"] = this.collections.Values.Sum(collection => collection.Count),
                ["collectionMs"] = Math.Round(this.collections.Values.Sum(collection => collection.Ms), 3),
                ["collectedIn"] = new JArray(this.collections.Values
                    .OrderByDescending(collection => collection.Ms)
                    .Take(top)
                    .Select(collection => (object)new JObject
                    {
                        ["thread"] = collection.Thread,
                        ["markers"] = collection.Markers,
                        ["count"] = collection.Count,
                        ["ms"] = Math.Round(collection.Ms, 3),
                    })
                    .ToArray()),
                ["byCount"] = Top(this.sites, top, site => site.Count),
                ["byBytes"] = Top(this.sites, top, site => site.Bytes),
            };

            if (read < this.frames)
            {
                reply["notes"] = new JArray($"The Profiler recorded {read} of {this.frames} frames.");
            }

            return reply;
        }

        private void Add(RawFrameDataView view, int frame)
        {
            var allocation = view.GetMarkerId("GC.Alloc");
            var collection = view.GetMarkerId("GC.Collect");

            for (var i = 0; i < view.sampleCount; i++)
            {
                var marker = view.GetSampleMarkerId(i);

                if (marker == FrameDataView.invalidMarkerId)
                {
                    continue;
                }

                if (marker == collection)
                {
                    this.AddCollection(view, i);
                }
                else if (marker == allocation)
                {
                    var bytes = view.GetSampleMetadataCount(i) > 0 ? view.GetSampleMetadataAsLong(i, 0) : 0;
                    Add(this.sites, this.CallersOf(view, i), bytes, frame);
                }
            }
        }

        private void AddCollection(RawFrameDataView view, int sample)
        {
            var enclosing = Enclosing(sample, view.GetSampleChildrenCountRecursive);
            enclosing.Reverse();
            var markers = string.Join(" < ", enclosing.Take(ShownMarkers).Select(view.GetSampleName));
            var key = $"{view.threadName}\n{markers}";

            if (!this.collections.TryGetValue(key, out var collection))
            {
                collection = new Collection { Thread = view.threadName, Markers = markers };
                this.collections.Add(key, collection);
            }

            collection.Count++;
            collection.Ms += view.GetSampleTimeMs(sample);
        }

        private string CallersOf(RawFrameDataView view, int sample)
        {
            this.stack.Clear();
            this.callers.Clear();
            view.GetSampleCallstack(sample, this.stack);

            foreach (var address in this.stack)
            {
                if (!this.methods.TryGetValue(address, out var method))
                {
                    method = ShortName(view.ResolveMethodInfo(address).methodName ?? string.Empty);
                    this.methods.Add(address, method);
                }

                if (method.Length > 0)
                {
                    this.callers.Add(method);
                }

                if (this.callers.Count == ShownCallers)
                {
                    break;
                }
            }

            return this.callers.Count > 0 ? string.Join(" < ", this.callers) : $"(no managed caller, {view.threadName})";
        }

        internal sealed class Site
        {
            public long Count;
            public long Bytes;
            public int Frames;
            public int LastFrame = -1;
        }

        private sealed class Collection
        {
            public string Thread;
            public string Markers;
            public int Count;
            public double Ms;
        }
    }
}
