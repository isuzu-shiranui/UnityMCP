using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

using Newtonsoft.Json.Linq;

using NUnit.Framework;

using UnityEditor;

using UnityEditorInternal;

using UnityEngine;
using UnityEngine.TestTools;

using UnityMCP.Editor.Core;
using UnityMCP.Editor.Handlers;

namespace UnityMCP.Editor.Tests
{
    [TestFixture]
    internal sealed class LapMeasurementTests
    {
        private string folder;
        private SnippetExecution execution;

        [SetUp]
        public void SetUp()
        {
            this.folder = Path.Combine(Path.GetTempPath(), "unity-mcp-laps-" + Guid.NewGuid().ToString("N"));
            this.execution = new SnippetExecution();
            SnippetExecution.Current = this.execution;
        }

        [TearDown]
        public void TearDown()
        {
            FrameSequencer.CancelAll("Test teardown.");
            SnippetExecution.Current = null;
            this.execution.Dispose();

            if (Directory.Exists(this.folder))
            {
                Directory.Delete(this.folder, true);
            }
        }

        [UnityTest]
        public IEnumerator EachLapRunsTheSamePathAndIsSaved()
        {
            var steps = new List<int>();
            var enabled = ProfilerDriver.enabled;
            var delta = Time.captureDeltaTime;
            var path = Path.Combine(this.folder, "new", "laps.json");
            var run = McpSnippet.Measure(path, 4, 2, steps.Add, 0.02f, 60);

            yield return WaitFor(run);

            Assert.That(run.Exception, Is.Null);
            Assert.That(steps, Is.EqualTo(new[] { 0, 0, 1, 2, 3, 0, 0, 1, 2, 3 }));
            Assert.That(Time.captureDeltaTime, Is.EqualTo(delta));
            Assert.That(ProfilerDriver.enabled, Is.EqualTo(enabled));

            var saved = JObject.Parse(File.ReadAllText(path));
            Assert.That(saved["recordedFrames"].Select(value => (int)value), Is.EqualTo(new[] { 4, 4 }));
            Assert.That(saved["frameMs"]["median"].Count(), Is.EqualTo(2));
            Assert.That(saved["mainThread"]["busyMs"].Count(), Is.EqualTo(2));
            Assert.That(saved["host"]["referenceMs"].Count(), Is.EqualTo(2));
            Assert.That(saved["worstFrames"].Count(), Is.EqualTo(2));
            Assert.That((double)saved["worstFrames"][0]["ms"], Is.EqualTo((double)saved["frameMs"]["worst"][0]).Within(0.01));
            Assert.That((double)saved["mainThread"]["busyMs"][0], Is.GreaterThan(0));
            Assert.That(((JObject)saved["markers"]).Properties().All(marker => marker.Value["selfMs"].Count() == 2), Is.True);
            Assert.That(((JObject)saved["markers"]).Count, Is.GreaterThan(0));
            Assert.That((string)run.Result["saved"], Does.EndWith("new/laps.json"));
            Assert.That(run.Result["markers"], Is.Null);
        }

        [UnityTest]
        public IEnumerator EachLapBeginsAgainAndSettlesBeforeItIsMeasured()
        {
            var calls = new List<string>();
            var run = McpSnippet.Measure(
                Path.Combine(this.folder, "laps.json"), 2, 2, i => calls.Add($"step {i}"), 0, 60,
                lap => calls.Add($"lap {lap}"), 0);

            yield return WaitFor(run);

            Assert.That(run.Exception, Is.Null);
            Assert.That(calls, Is.EqualTo(new[] { "lap 0", "step 0", "step 0", "step 1", "lap 1", "step 0", "step 0", "step 1" }));
            Assert.That((string)run.Result["editorStarted"], Does.Match("^[0-9]{4}-.*Z$"));
        }

        [UnityTest]
        public IEnumerator EditorCodeOutsideASnippetCanMeasureToo()
        {
            SnippetExecution.Current = null;
            var main = System.Threading.Thread.CurrentThread.ManagedThreadId;
            var steppedOn = 0;
            var measured = McpSnippet.Measure(
                Path.Combine(this.folder, "laps.json"), 2, 1, i => steppedOn = System.Threading.Thread.CurrentThread.ManagedThreadId, 0, 60);

            yield return WaitFor(measured);

            var allocated = McpSnippet.Allocations(2, null, 5, 60);

            yield return WaitFor(allocated);

            Assert.That(measured.Exception, Is.Null);
            Assert.That(steppedOn, Is.EqualTo(main));
            Assert.That(allocated.Exception, Is.Null);
        }

        [UnityTest]
        public IEnumerator WarmupLapsRunButAreNotMeasured()
        {
            var calls = new List<string>();
            var run = McpSnippet.Measure(
                Path.Combine(this.folder, "laps.json"), 2, 1, i => calls.Add($"step {i}"), 0, 60,
                lap => calls.Add($"lap {lap}"), 0, 2);

            yield return WaitFor(run);

            Assert.That(run.Exception, Is.Null);
            Assert.That(calls, Is.EqualTo(new[]
            {
                "lap -2", "step 0", "step 0", "step 1", "lap -1", "step 0", "step 0", "step 1", "lap 0", "step 0", "step 0", "step 1",
            }));
            Assert.That(run.Result["frameMs"]["median"].Count(), Is.EqualTo(1));
            Assert.That((int)run.Result["warmupLaps"], Is.EqualTo(2));
        }

        [TestCase(-1)]
        [TestCase(21)]
        public void WarmingUpOutOfRangeIsRefused(int warmupLaps)
        {
            Assert.Throws<ArgumentOutOfRangeException>(
                () => McpSnippet.Measure(Path.Combine(this.folder, "laps.json"), warmupLaps: warmupLaps));
        }

        [UnityTest]
        public IEnumerator TheMarkerSetAsideIsTakenOffTheFrameItRanIn()
        {
            var marker = new Unity.Profiling.ProfilerMarker("McpTest.Aside");

            using (marker.Auto())
            {
            }

            var path = Path.Combine(this.folder, "laps.json");
            var run = LapMeasurement.Run(
                path, 8, 2, i =>
                {
                    if (i == 3)
                    {
                        using (marker.Auto())
                        {
                            System.Threading.Thread.Sleep(200);
                        }
                    }
                },
                0, null, 2, 0, "McpTest.Aside");

            while (run.MoveNext())
            {
                yield return null;
            }

            var saved = JObject.Parse(File.ReadAllText(path));
            var all = saved["frameMs"]["worst"].Select(value => (double)value).ToArray();
            var without = saved["frameMsWithoutFileClosing"]["worst"].Select(value => (double)value).ToArray();
            Assert.That(all, Has.All.GreaterThanOrEqualTo(200), saved["frameMs"].ToString());
            Assert.That(without, Has.All.LessThan(150), saved["frameMsWithoutFileClosing"].ToString());
        }

        [Test]
        public void FramesWithoutTheMarkerAreLeftOutWhenALapCouldNotTimeIt()
        {
            var timed = new MarkerRanking.Lap { AsideMs = new[] { 0d, 90d } };
            timed.FrameMs.AddRange(new[] { 10d, 100d });
            var untimed = new MarkerRanking.Lap();
            untimed.FrameMs.AddRange(new[] { 10d, 11d });

            Assert.That((double)LapMeasurement.Report(new[] { timed }, 2)["frameMsWithoutFileClosing"]["worst"][0], Is.EqualTo(10));
            Assert.That(LapMeasurement.Report(new[] { timed, untimed }, 2)["frameMsWithoutFileClosing"], Is.Null);
        }

        [TestCase(-1)]
        [TestCase(3601)]
        public void SettlingOutOfRangeIsRefused(int settleFrames)
        {
            Assert.Throws<ArgumentOutOfRangeException>(
                () => McpSnippet.Measure(Path.Combine(this.folder, "laps.json"), settleFrames: settleFrames));
        }

        [UnityTest]
        public IEnumerator AStepThatThrowsEndsTheMeasurementAndRestoresTime()
        {
            var delta = Time.captureDeltaTime;
            var enabled = ProfilerDriver.enabled;
            var path = Path.Combine(this.folder, "laps.json");
            var run = McpSnippet.Measure(
                path, 4, 1, i =>
                {
                    if (i == 2)
                    {
                        throw new InvalidOperationException("off the path");
                    }
                },
                0.02f, 60);

            yield return WaitFor(run);

            Assert.That(run.Exception?.InnerException?.Message, Is.EqualTo("off the path"));
            Assert.That(Time.captureDeltaTime, Is.EqualTo(delta));
            Assert.That(ProfilerDriver.enabled, Is.EqualTo(enabled));
            Assert.That(File.Exists(path), Is.False);
        }

        [UnityTest]
        public IEnumerator AMeasurementThatRunsOutOfTimeStops()
        {
            var run = McpSnippet.Measure(Path.Combine(this.folder, "laps.json"), 300, 20, null, 0, 0.001);

            yield return WaitFor(run);

            Assert.That(run.Exception?.InnerException, Is.InstanceOf<TimeoutException>());
        }

        [TestCase(0, 3, 0f)]
        [TestCase(301, 3, 0f)]
        [TestCase(10, 0, 0f)]
        [TestCase(10, 3, -1f)]
        [TestCase(10, 3, float.NaN)]
        public void AnArgumentOutOfRangeIsRefused(int frames, int laps, float deltaTime)
        {
            Assert.Throws<ArgumentOutOfRangeException>(
                () => McpSnippet.Measure(Path.Combine(this.folder, "laps.json"), frames, laps, null, deltaTime));
        }

        [UnityTest]
        public IEnumerator AllocationsAreFoundByTheMethodThatMadeThem()
        {
            var enabled = ProfilerDriver.enabled;
            var stacks = ProfilerDriver.memoryRecordMode;
            var steps = new List<int>();
            var run = McpSnippet.Allocations(
                4, i =>
                {
                    steps.Add(i);
                    AllocateForTheTest();
                },
                50, 60);

            yield return WaitFor(run);

            Assert.That(run.Exception, Is.Null);
            Assert.That(steps, Is.EqualTo(new[] { 0, 1, 2, 3 }));
            Assert.That(ProfilerDriver.enabled, Is.EqualTo(enabled));
            Assert.That(ProfilerDriver.memoryRecordMode, Is.EqualTo(stacks));

            var row = run.Result["byBytes"].FirstOrDefault(site => ((string)site["callers"]).Contains(nameof(AllocateForTheTest)));
            Assert.That(row, Is.Not.Null, run.Result.ToString());
            Assert.That((long)row["bytes"], Is.GreaterThanOrEqualTo(3 * 1_000_000));
        }

        [TestCase(0, 10)]
        [TestCase(301, 10)]
        [TestCase(10, 0)]
        [TestCase(10, 51)]
        public void AnAllocationRecordingOutOfRangeIsRefused(int frames, int top)
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => McpSnippet.Allocations(frames, null, top));
        }

        [Test]
        public void AllocationsOfOneSiteAreAddedUpOverFrames()
        {
            var sites = new Dictionary<string, AllocationRanking.Site>();
            AllocationRanking.Add(sites, "Often", 10, 1);
            AllocationRanking.Add(sites, "Often", 10, 1);
            AllocationRanking.Add(sites, "Often", 10, 2);
            AllocationRanking.Add(sites, "Large", 1000, 2);

            var byCount = AllocationRanking.Top(sites, 1, site => site.Count);
            var byBytes = AllocationRanking.Top(sites, 1, site => site.Bytes);

            Assert.That((string)byCount[0]["callers"], Is.EqualTo("Often"));
            Assert.That((int)byCount[0]["count"], Is.EqualTo(3));
            Assert.That((int)byCount[0]["bytes"], Is.EqualTo(30));
            Assert.That((int)byCount[0]["frames"], Is.EqualTo(2));
            Assert.That((string)byBytes.Single()["callers"], Is.EqualTo("Large"));
        }

        [UnityTest]
        public IEnumerator ACollectionIsReportedWithItsThreadAndTheMarkersAroundIt()
        {
            var marker = new Unity.Profiling.ProfilerMarker("McpTest.Collects");
            var run = McpSnippet.Allocations(
                3, i =>
                {
                    using (marker.Auto())
                    {
                        GC.Collect();
                    }
                },
                50, 60);

            yield return WaitFor(run);

            Assert.That(run.Exception, Is.Null);
            var row = run.Result["collectedIn"].FirstOrDefault(site => ((string)site["markers"]).Contains("McpTest.Collects"));
            Assert.That(row, Is.Not.Null, run.Result.ToString());
            Assert.That((string)row["thread"], Is.EqualTo("Main Thread"));
            Assert.That((int)row["count"], Is.GreaterThanOrEqualTo(2));
            Assert.That((int)run.Result["collections"], Is.GreaterThanOrEqualTo((int)row["count"]));
        }

        [TestCase("Game.dll!Game.World::Loader.Load()", "Game.World.Loader.Load()")]
        [TestCase("Game.dll!::Loader.Load()", "Loader.Load()")]
        [TestCase("", "")]
        public void AMethodIsNamedWithoutItsAssembly(string method, string expected)
        {
            Assert.That(AllocationRanking.ShortName(method), Is.EqualTo(expected));
        }

        [Test]
        public void OnlyTheSamplesAroundASampleEncloseIt()
        {
            // 0 thread > (1 > (2, 3), 4 > (5 > (6)))
            var descendants = new[] { 6, 2, 0, 0, 2, 1, 0 };

            Assert.That(AllocationRanking.Enclosing(6, i => descendants[i]), Is.EqualTo(new[] { 4, 5 }));
            Assert.That(AllocationRanking.Enclosing(3, i => descendants[i]), Is.EqualTo(new[] { 1 }));
            Assert.That(AllocationRanking.Enclosing(1, i => descendants[i]), Is.Empty);
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static void AllocateForTheTest() => GC.KeepAlive(new byte[1_000_000]);

        [Test]
        public void AGpuTimeIsPerFrameOfTheGameHoweverManyGpuFramesTheEditorCloses()
        {
            var once = MarkerRanking.GpuCost(new long[] { 20_000_000, 22_000_000 }, 2);
            var twice = MarkerRanking.GpuCost(new long[] { 20_000_000, 0, 22_000_000, 0 }, 2);

            Assert.That(once.Average, Is.EqualTo(21).Within(0.001));
            Assert.That(twice.Average, Is.EqualTo(21).Within(0.001));
            Assert.That(twice.Worst, Is.EqualTo(22).Within(0.001));
        }

        [TestCase("Graphics.DrawProcedural", true)]
        [TestCase("RenderLoop.Draw", true)]
        [TestCase("Compute.Dispatch", true)]
        [TestCase("Camera.Render", false)]
        [TestCase("DrawTransparentObjects", false)]
        [TestCase("Render.OpaqueGeometry", false)]
        public void OnlyMarkersIssuedForEveryDrawAreKeptOffTheGpu(string marker, bool perDraw)
        {
            Assert.That(MarkerRanking.IsPerDraw(marker), Is.EqualTo(perDraw));
        }

        [Test]
        public void AGpuTimeReadBeforeTheGpuWroteItIsLeftOut()
        {
            var cost = MarkerRanking.GpuCost(new[] { 20_000_000, -5, 1_798_296_980_601_000_000 }, 3);

            Assert.That(cost.Average, Is.EqualTo(20).Within(0.001));
            Assert.That(cost.Worst, Is.EqualTo(20).Within(0.001));
            Assert.That(MarkerRanking.GpuCost(new[] { 1_798_296_980_601_000_000 }, 1).Worst, Is.Zero);
        }

        [Test]
        public void AMarkerOneLapDidNotRunCountsAsNothingThere()
        {
            var first = new MarkerRanking.Lap();
            first.FrameMs.AddRange(new[] { 1d, 2d, 3d, 40d });
            first.Markers["Main Thread/Tick"] = new MarkerRanking.Cost(2, 3, 5);
            var second = new MarkerRanking.Lap();
            second.FrameMs.AddRange(new[] { 5d });
            second.Markers["GPU/Draw"] = new MarkerRanking.Cost(1, 1, 0);

            var report = LapMeasurement.Report(new[] { first, second }, 4);

            Assert.That(report["markers"]["Main Thread/Tick"]["selfMs"].Select(value => (double)value), Is.EqualTo(new[] { 2d, 0d }));
            Assert.That(report["markers"]["Main Thread/Tick"]["calls"].Select(value => (double)value), Is.EqualTo(new[] { 5d, 0d }));
            Assert.That(report["markers"]["GPU/Draw"]["calls"], Is.Null);
            Assert.That(report["frameMs"]["median"].Select(value => (double)value), Is.EqualTo(new[] { 2d, 5d }));
            Assert.That(report["frameMs"]["p95"].Select(value => (double)value), Is.EqualTo(new[] { 40d, 5d }));
        }

        [Test]
        public void ErrorsAreReportedPerLapWithTheMostFrequentFirst()
        {
            var clean = new MarkerRanking.Lap();
            clean.FrameMs.Add(1);
            var broken = new MarkerRanking.Lap
            {
                Errors = 5,
                ErrorMessages = new Dictionary<string, int> { ["rare"] = 1, ["often"] = 4 },
            };
            broken.FrameMs.Add(1);

            var report = LapMeasurement.Report(new[] { clean, broken }, 1);

            Assert.That(report["loggedErrors"].Select(value => (int)value), Is.EqualTo(new[] { 0, 5 }));
            Assert.That((string)report["errorMessages"][0]["message"], Is.EqualTo("often"));
            Assert.That((int)report["errorMessages"][0]["count"], Is.EqualTo(4));
            Assert.That(LapMeasurement.Report(new[] { clean }, 1)["errorMessages"], Is.Null);
        }

        [Test]
        public void ThePackagesAreSavedWithTheirVersions()
        {
            var lap = new MarkerRanking.Lap();
            lap.FrameMs.Add(1);
            var own = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(LapMeasurement).Assembly);

            var report = LapMeasurement.Report(new[] { lap }, 1);

            Assert.That($"{own.name}@{(string)report["packages"][own.name]}", Is.EqualTo(own.packageId));
            Assert.That(Directory.Exists(Path.Combine((string)report["project"], "Assets")), Is.True);
        }

        private static IEnumerator WaitFor(Task task)
        {
            var givesUpAt = EditorApplication.timeSinceStartup + 30;

            while (!task.IsCompleted && EditorApplication.timeSinceStartup < givesUpAt)
            {
                yield return null;
            }

            Assert.That(task.IsCompleted, Is.True, "The measurement never ended.");
        }
    }
}
