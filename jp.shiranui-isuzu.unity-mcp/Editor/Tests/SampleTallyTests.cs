using System.Linq;

using Newtonsoft.Json.Linq;

using NUnit.Framework;

using UnityMCP.Editor.Handlers;

namespace UnityMCP.Editor.Tests
{
    internal sealed class SampleTallyTests
    {
        [Test]
        public void SelfTimeLeavesOutTheChildrenAndTheThreadItselfIsNotListed()
        {
            var tally = new SampleTally();
            Add(tally, ("Main Thread", 10, 1), ("Loop", 9, 2), ("Heavy", 6, 0), ("Light", 1, 0));

            var bySelf = tally.Top(10, 1, bySelf: true);
            Assert.That(Names(bySelf), Is.EqualTo(new[] { "Heavy", "Loop", "Light" }));
            Assert.That((double)Row(bySelf, "Loop")["selfMs"], Is.EqualTo(2d));
            Assert.That((double)Row(bySelf, "Loop")["totalMs"], Is.EqualTo(9d));

            Assert.That(Names(tally.Top(1, 1, bySelf: false)), Is.EqualTo(new[] { "Loop" }));
        }

        [Test]
        public void AMarkerInsideItselfDoesNotCountItsTimeTwice()
        {
            var tally = new SampleTally();
            Add(tally, ("Main Thread", 10, 1), ("Walk", 8, 1), ("Walk", 5, 0));

            var row = Row(tally.Top(10, 1, bySelf: true), "Walk");
            Assert.That((double)row["totalMs"], Is.EqualTo(8d));
            Assert.That((double)row["selfMs"], Is.EqualTo(8d));
            Assert.That((double)row["calls"], Is.EqualTo(2d));
        }

        [Test]
        public void SeveralFramesAreAveraged()
        {
            var tally = new SampleTally();
            Add(tally, ("Main Thread", 10, 1), ("Tick", 4, 0));
            Add(tally, ("Main Thread", 10, 2), ("Tick", 1, 0), ("Tick", 1, 0));

            var row = Row(tally.Top(10, 2, bySelf: true), "Tick");
            Assert.That((double)row["selfMs"], Is.EqualTo(3d));
            Assert.That((double)row["calls"], Is.EqualTo(1.5d));
        }

        private static void Add(SampleTally tally, params (string Name, int Milliseconds, int Children)[] samples) =>
            tally.Add(samples.Length, i => samples[i].Name, i => (ulong)samples[i].Milliseconds * 1_000_000UL, i => samples[i].Children);

        private static string[] Names(JArray rows) => rows.Select(row => (string)row["marker"]).ToArray();

        private static JToken Row(JArray rows, string marker) => rows.Single(row => (string)row["marker"] == marker);
    }
}
