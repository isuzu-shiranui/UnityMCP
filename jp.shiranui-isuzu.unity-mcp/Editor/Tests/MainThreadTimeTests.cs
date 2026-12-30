using System.Collections.Generic;
using System.Linq;

using NUnit.Framework;

using UnityMCP.Editor.Handlers;

namespace UnityMCP.Editor.Tests
{
    [TestFixture]
    internal sealed class MainThreadTimeTests
    {
        private const long Ms = 1_000_000;
        private static readonly (long Start, long End)[] NoWaits = new (long Start, long End)[0];

        [Test]
        public void AWaitIsSplitByTheThreadsThatWorkedMeanwhile()
        {
            var time = new MainThreadTime();
            time.Add(
                0, 20 * Ms,
                new[] { Work(0, 8), Wait(8, 20, "PlayerLoop > Gfx.WaitForRenderThread") },
                new[]
                {
                    Thread(MainThreadTime.Kind.Render, (6, 11, "Draw")),
                    Thread(MainThreadTime.Kind.Job, (9, 13, "Cull")),
                    Thread(MainThreadTime.Kind.Other, (12, 14, "Submit")),
                },
                NoWaits);

            Assert.That(Part(time, MainThreadTime.Busy), Is.EqualTo(8));
            Assert.That(Part(time, MainThreadTime.WaitRenderThread), Is.EqualTo(3));
            Assert.That(Part(time, MainThreadTime.WaitJobs), Is.EqualTo(2));
            Assert.That(Part(time, MainThreadTime.WaitOtherThreads), Is.EqualTo(1));
            Assert.That(Part(time, MainThreadTime.WaitGpuOrOs), Is.EqualTo(6));

            var place = time.Places().Single();
            Assert.That((string)place["at"], Is.EqualTo("PlayerLoop > Gfx.WaitForRenderThread"));
            Assert.That((double)place["ms"], Is.EqualTo(12));
            Assert.That((string)place["meanwhile"][0]["marker"], Is.EqualTo("Job/Cull"));
            Assert.That((double)place["meanwhile"][0]["ms"], Is.EqualTo(4));
        }

        [Test]
        public void TheEditorTheProfilerAndBatchModeAreNotWorkOfTheGame()
        {
            var time = new MainThreadTime();
            time.Add(
                0, 30 * Ms,
                new[]
                {
                    Work(0, 10), new MainThreadTime.Span(10 * Ms, 11 * Ms, "Profiler.FlushMemoryCounters"),
                    Wait(11, 16, "PostLateUpdate.BatchModeUpdate > Semaphore.WaitForSignal"),
                    new MainThreadTime.Span(16 * Ms, 26 * Ms, "EditorLoop"),
                },
                new[] { Thread(MainThreadTime.Kind.Render, (17, 19, "Draw")) },
                new[] { (17 * Ms, 24 * Ms), (90 * Ms, 95 * Ms) });

            Assert.That(Part(time, MainThreadTime.Profiler), Is.EqualTo(1));
            Assert.That(Part(time, MainThreadTime.WaitBatchMode), Is.EqualTo(5));
            Assert.That(Part(time, MainThreadTime.WaitRenderThread), Is.EqualTo(2), "The render thread still worked when the wait for the GPU began.");
            Assert.That(Part(time, MainThreadTime.WaitGpuOrOs), Is.EqualTo(5));
            Assert.That(Part(time, MainThreadTime.Editor), Is.EqualTo(3));
            Assert.That(Part(time, MainThreadTime.Busy), Is.EqualTo(14), "The last 4 ms have no marker.");
            Assert.That(MainThreadTime.Parts.Sum(part => Part(time, part)), Is.EqualTo(30).Within(0.001));
        }

        [Test]
        public void TheRenderThreadBlockedOnTheGpuIsAWaitForTheGpu()
        {
            var time = new MainThreadTime();
            time.Add(
                0, 20 * Ms,
                new[] { new MainThreadTime.Span(0, 20 * Ms, "EditorLoop") },
                new[]
                {
                    Thread(MainThreadTime.Kind.Render, (0, 6, "Draw"), (6, 20, "RenderLoop")),
                    Thread(MainThreadTime.Kind.Job, (0, 20, "Profiler.ParseThreadData")),
                },
                new[] { (2 * Ms, 18 * Ms) });

            Assert.That(Part(time, MainThreadTime.WaitRenderThread), Is.EqualTo(4));
            Assert.That(Part(time, MainThreadTime.WaitJobs), Is.EqualTo(0));
            Assert.That(Part(time, MainThreadTime.WaitGpuOrOs), Is.EqualTo(12));
            Assert.That(Part(time, MainThreadTime.Editor), Is.EqualTo(4));
            Assert.That((string)time.Places().Single()["at"], Is.EqualTo(MainThreadTime.GpuPaceWait));
        }

        [Test]
        public void ReadingFilesDoesNotHideAWaitForTheGpu()
        {
            var reading = new MainThreadTime.Track(
                MainThreadTime.Kind.Other, "Loading",
                new List<MainThreadTime.Span> { new(0, 20 * Ms, "AsyncReadManager.ReadFile") });
            var time = new MainThreadTime();
            time.Add(
                0, 20 * Ms,
                new[] { Wait(0, 5, "Loading.WaitForRead"), new MainThreadTime.Span(5 * Ms, 20 * Ms, "EditorLoop") },
                new[] { reading }, new[] { (5 * Ms, 15 * Ms) });

            Assert.That(Part(time, MainThreadTime.WaitOtherThreads), Is.EqualTo(5), "A wait elsewhere can be for the file.");
            Assert.That(Part(time, MainThreadTime.WaitGpuOrOs), Is.EqualTo(10));
        }

        [Test]
        public void TheLongestFrameSaysWhichOneItWasAndWhatItWaitedFor()
        {
            var time = new MainThreadTime();
            time.Add(0, 10 * Ms, new[] { Wait(2, 5, "A") }, new MainThreadTime.Track[0], NoWaits);
            time.Add(10 * Ms, 50 * Ms, new[] { Wait(12, 42, "B"), Wait(43, 45, "A") }, new MainThreadTime.Track[0], NoWaits);
            time.Add(50 * Ms, 60 * Ms, new[] { Work(50, 60) }, new MainThreadTime.Track[0], NoWaits);

            // Each step is called near the end of the frame before the one that shows it.
            var worst = time.Worst(new[] { -1 * Ms, 9 * Ms, 49 * Ms });

            Assert.That((int)worst["frame"], Is.EqualTo(1));
            Assert.That((double)worst["ms"], Is.EqualTo(40));
            Assert.That((double)worst[MainThreadTime.Busy], Is.EqualTo(8));
            Assert.That(worst["waits"].Select(wait => $"{wait["at"]} {(double)wait["ms"]}"), Is.EqualTo(new[] { "B 30", "A 2" }));
            Assert.That((double)time.Places()[0]["ms"], Is.EqualTo(10), "Averaged over the three frames.");
        }

        [Test]
        public void AJobRunInsideAWaitIsWork()
        {
            // thread > (PlayerLoop > (WaitForJobGroupID > (Cull)))
            var names = new[] { "Main Thread", "PlayerLoop", "WaitForJobGroupID", "Cull" };
            var starts = new long[] { 0, 0, 2, 4 };
            var durations = new long[] { 10, 10, 6, 1 };
            var descendants = new[] { 3, 2, 1, 0 };

            var all = MainThreadTime.Leaves(4, i => names[i], i => starts[i], i => durations[i], i => descendants[i], true);
            var busy = MainThreadTime.Leaves(4, i => names[i], i => starts[i], i => durations[i], i => descendants[i], false);

            Assert.That(
                all.Select(leaf => $"{leaf.Start}-{leaf.End} {leaf.Path ?? leaf.Name}"),
                Is.EqualTo(new[]
                {
                    "0-2 PlayerLoop", "2-4 PlayerLoop > WaitForJobGroupID", "4-5 Cull", "5-8 PlayerLoop > WaitForJobGroupID", "8-10 PlayerLoop",
                }));
            Assert.That(busy.Select(leaf => leaf.Name), Is.EqualTo(new[] { "PlayerLoop", "Cull", "PlayerLoop" }));
        }

        [TestCase("Idle", true)]
        [TestCase("Semaphore.WaitForSignal", true)]
        [TestCase("Gfx.WaitForPresentOnGfxThread", true)]
        [TestCase("JobHandle.Complete", true)]
        [TestCase("Waiter.Update", false)]
        [TestCase("PlayerLoop", false)]
        public void WaitsAreKnownByName(string marker, bool waits)
        {
            Assert.That(MainThreadTime.IsWait(marker), Is.EqualTo(waits));
        }

        private static MainThreadTime.Span Work(long from, long to) => new(from * Ms, to * Ms, "Update");

        private static MainThreadTime.Span Wait(long from, long to, string path) => new(from * Ms, to * Ms, "Wait", path);

        private static MainThreadTime.Track Thread(MainThreadTime.Kind kind, params (long From, long To, string Name)[] busy) =>
            new(kind, kind.ToString(), busy.Select(span => new MainThreadTime.Span(span.From * Ms, span.To * Ms, span.Name)).ToList());

        private static double Part(MainThreadTime time, string part) => time.Frames[part].Single();
    }
}
