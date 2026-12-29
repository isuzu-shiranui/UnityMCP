using System;
using System.Collections.Generic;
using System.Linq;

using Newtonsoft.Json.Linq;

namespace UnityMCP.Editor.Handlers
{
    /// <summary>
    /// Adds the profiler samples of one thread up by marker name, over any number of frames.
    /// </summary>
    internal sealed class SampleTally
    {
        private readonly Dictionary<string, Entry> entries = new(StringComparer.Ordinal);
        private readonly List<Open> stack = new();
        private readonly Dictionary<string, int> openByName = new(StringComparer.Ordinal);

        /// <summary>Adds one frame's samples.</summary>
        /// <param name="count">
        /// Number of samples. They are in depth-first order, and the first is the thread itself,
        /// which spans the whole frame and is left out.
        /// </param>
        /// <param name="name">Marker name of the sample at an index.</param>
        /// <param name="nanoseconds">Duration of the sample at an index, its children included.</param>
        /// <param name="children">Number of direct children of the sample at an index.</param>
        public void Add(int count, Func<int, string> name, Func<int, ulong> nanoseconds, Func<int, int> children)
        {
            this.stack.Clear();
            this.openByName.Clear();

            for (var i = 0; i < count; i++)
            {
                var time = (long)nanoseconds(i);

                if (this.stack.Count > 0)
                {
                    var parent = this.stack[this.stack.Count - 1];
                    parent.ChildTime += time;
                    parent.ChildrenLeft--;
                }

                var marker = i == 0 ? null : name(i);

                // A marker inside itself is already covered by the outer sample; adding both would
                // report more time than passed.
                if (marker != null)
                {
                    this.openByName.TryGetValue(marker, out var depth);
                    this.openByName[marker] = depth + 1;

                    var entry = this.EntryOf(marker);
                    entry.Calls++;

                    if (depth == 0)
                    {
                        entry.Total += time;
                    }
                }

                this.stack.Add(new Open { Name = marker, Time = time, ChildrenLeft = children(i) });

                while (this.stack.Count > 0 && this.stack[this.stack.Count - 1].ChildrenLeft <= 0)
                {
                    this.Close();
                }
            }

            while (this.stack.Count > 0)
            {
                this.Close();
            }
        }

        /// <summary>The markers that cost most, as averages over <paramref name="frames"/> frames.</summary>
        public JArray Top(int limit, int frames, bool bySelf, Func<string, bool> skip = null)
        {
            return new JArray(this.entries
                .Where(pair => skip == null || !skip(pair.Key))
                .OrderByDescending(pair => bySelf ? pair.Value.Self : pair.Value.Total)
                .ThenBy(pair => pair.Key, StringComparer.Ordinal)
                .Take(limit)
                .Select(pair => (object)new JObject
                {
                    ["marker"] = pair.Key,
                    ["selfMs"] = PerFrame(pair.Value.Self, frames),
                    ["totalMs"] = PerFrame(pair.Value.Total, frames),
                    ["calls"] = Math.Round((double)pair.Value.Calls / frames, 1),
                })
                .ToArray());
        }

        /// <summary>Every marker's cost as an average over <paramref name="frames"/> frames, unrounded.</summary>
        public IEnumerable<(string Marker, double SelfMs, double TotalMs, double Calls)> PerFrame(int frames) =>
            this.entries.Select(pair => (
                pair.Key,
                pair.Value.Self / 1_000_000.0 / frames,
                pair.Value.Total / 1_000_000.0 / frames,
                (double)pair.Value.Calls / frames));

        private static double PerFrame(long nanoseconds, int frames) =>
            Math.Round(nanoseconds / 1_000_000.0 / frames, 3);

        private void Close()
        {
            var open = this.stack[this.stack.Count - 1];
            this.stack.RemoveAt(this.stack.Count - 1);

            if (open.Name == null)
            {
                return;
            }

            this.openByName[open.Name]--;

            // Timestamps are rounded per sample, so children can add up to slightly more than their parent.
            this.EntryOf(open.Name).Self += Math.Max(0, open.Time - open.ChildTime);
        }

        private Entry EntryOf(string marker)
        {
            if (!this.entries.TryGetValue(marker, out var entry))
            {
                entry = new Entry();
                this.entries.Add(marker, entry);
            }

            return entry;
        }

        private sealed class Entry
        {
            public long Self;
            public long Total;
            public long Calls;
        }

        private sealed class Open
        {
            public string Name;
            public long Time;
            public long ChildTime;
            public int ChildrenLeft;
        }
    }
}
