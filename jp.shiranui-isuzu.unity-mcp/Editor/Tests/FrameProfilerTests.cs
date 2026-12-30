using System.Collections;
using System.Linq;

using Newtonsoft.Json.Linq;

using NUnit.Framework;

using UnityEditor;
using UnityEditor.Compilation;

using UnityEditorInternal;

using UnityEngine.Rendering;
using UnityEngine.TestTools;

using UnityMCP.Editor.Core;
using UnityMCP.Editor.Handlers;
using UnityMCP.Editor.Tools;

namespace UnityMCP.Editor.Tests
{
    internal sealed class FrameProfilerTests
    {
        [Test]
        public void TheCountersThisToolNamesStillExistInThisEditor()
        {
            // Every counter is looked up by a string. A rename in a later Unity would otherwise
            // show up as a reply that quietly stopped carrying a figure.
            using var profiler = new FrameProfiler(4, null);

            Assert.That(profiler.Unavailable(), Is.Empty);
        }

        [Test]
        public void AWindowWithNoFramesInItYetCarriesNoFigures()
        {
            // A recorder collects from the frame it starts, so a read taken before any frame has
            // passed has to come back empty rather than with zeros.
            using var profiler = new FrameProfiler(8, null);

            Assert.That(((JObject)profiler.Read()).Properties(), Is.Empty);
        }

        [Test]
        public void OnlyUnoptimizedCodeCarriesAWarningAboutItsTimes()
        {
            Assert.That(FrameProfiler.OptimizationNote(CodeOptimization.Debug),
                Does.Contain("-releaseCodeOptimization"));
            Assert.That(FrameProfiler.OptimizationNote(CodeOptimization.Release), Is.Null);
        }

        [TestCase(true, RenderingThreadingMode.SingleThreaded, true)]
        [TestCase(true, RenderingThreadingMode.Direct, true)]
        [TestCase(true, RenderingThreadingMode.MultiThreaded, false)]
        [TestCase(true, RenderingThreadingMode.NativeGraphicsJobs, false)]
        [TestCase(false, RenderingThreadingMode.Direct, false)]
        public void OnlyAWindowlessEditorThatRendersOnTheMainThreadIsWarnedAbout(
            bool isBatchMode, RenderingThreadingMode mode, bool warned)
        {
            Assert.That(FrameProfiler.RenderThreadNote(isBatchMode, mode) != null, Is.EqualTo(warned));
        }

        [Test]
        public void FramesOutsideTheAllowedWindowAreRefusedWithTheRange()
        {
            foreach (var frames in new[] { 0, -1, 301 })
            {
                var thrown = Assert.Throws<McpToolException>(() => RenderTools.ProfileFrame(frames));
                Assert.That(thrown.Code, Is.EqualTo("invalid_params"));
                Assert.That(thrown.Message, Does.Contain("1 to 300"));
            }
        }

        [Test]
        public void ARankingOutsideTheAllowedLengthIsRefused()
        {
            foreach (var top in new[] { 0, 51 })
            {
                var thrown = Assert.Throws<McpToolException>(() => RenderTools.ProfileFrame(1, null, top));
                Assert.That(thrown.Code, Is.EqualTo("invalid_params"));
            }
        }

        [UnityTest]
        public IEnumerator ARankingNamesWhatRanAndLeavesTheProfilerAsItWas()
        {
            var enabled = ProfilerDriver.enabled;
            var profileEditor = ProfilerDriver.profileEditor;
            JObject ranked;

            using (var ranking = new MarkerRanking(5))
            {
                var givesUpAt = EditorApplication.timeSinceStartup + 10;

                while (ranking.Recorded < 5 && EditorApplication.timeSinceStartup < givesUpAt)
                {
                    yield return null;
                }

                ranked = ranking.Read(5);
            }

            Assert.That((int)ranked["frames"], Is.GreaterThanOrEqualTo(5));
            Assert.That(((JArray)ranked["mainThreadBySelf"]).Count, Is.EqualTo(5));
            Assert.That((double)ranked["mainThreadByTotal"][0]["totalMs"], Is.GreaterThan(0d));
            Assert.That(ProfilerDriver.enabled, Is.EqualTo(enabled));
            Assert.That(ProfilerDriver.profileEditor, Is.EqualTo(profileEditor));
        }

        [Test]
        public void MoreMarkersThanOneCallWillCarryAreRefused()
        {
            var markers = Enumerable.Range(0, 21).Select(i => "Marker" + i).ToArray();

            var thrown = Assert.Throws<McpToolException>(() => RenderTools.ProfileFrame(1, markers));
            Assert.That(thrown.Code, Is.EqualTo("invalid_params"));
            Assert.That(thrown.Message, Does.Contain("20"));
        }

        [Test]
        public void AMarkerNameThatMatchesNothingIsReportedRatherThanDroppedSilently()
        {
            using var profiler = new FrameProfiler(4, new[] { "NoSuchMarker.ThatAnyoneWouldDeclare" });

            // A caller who mistypes a marker name would otherwise read a reply that simply does not
            // mention it and conclude the marker never ran.
            Assert.That(profiler.Unavailable(), Does.Contain("NoSuchMarker.ThatAnyoneWouldDeclare"));

            // Its GPU recorder fails with it, and a second entry for the same name reads as a
            // second marker that is missing.
            Assert.That(profiler.Unavailable(),
                Does.Not.Contain(FrameProfiler.GpuKey("NoSuchMarker.ThatAnyoneWouldDeclare")));
        }
    }
}
