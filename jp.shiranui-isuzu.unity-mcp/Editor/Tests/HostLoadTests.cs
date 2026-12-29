using System;
using System.Diagnostics;
using System.Threading;

using NUnit.Framework;

using UnityEngine;

using UnityMCP.Editor.Handlers;

namespace UnityMCP.Editor.Tests
{
    [TestFixture]
    internal sealed class HostLoadTests
    {
        [Test]
        public void TheFixedCalculationTakesTime()
        {
            Assert.That(HostLoad.ReferenceMs(), Is.GreaterThan(0).And.LessThan(1000));
        }

        [Test]
        [UnityEngine.TestTools.UnityPlatform(RuntimePlatform.WindowsEditor)]
        public void WorkOfThisProcessIsNotThatOfOthers()
        {
            const int Threads = 4;
            var least = double.MaxValue;

            // Another program can start working between the two. Threads counted wrongly add to every attempt.
            for (var attempt = 0; attempt < 5 && least >= Threads - 1; attempt++)
            {
                var idle = Measure(0);
                Assert.That(idle, Is.GreaterThanOrEqualTo(0).And.LessThanOrEqualTo(Environment.ProcessorCount));
                least = Math.Min(least, Measure(Threads) - idle);
            }

            Assert.That(least, Is.LessThan(Threads - 1), "Four busy threads of this process were counted as another program's.");
        }

        private static double Measure(int threads)
        {
            var load = new HostLoad();
            var workers = new Thread[threads];

            for (var i = 0; i < threads; i++)
            {
                workers[i] = new Thread(Spin);
                workers[i].Start();
            }

            Spin();

            foreach (var worker in workers)
            {
                worker.Join();
            }

            return load.OtherCores().Value;
        }

        private static void Spin()
        {
            var watch = Stopwatch.StartNew();

            while (watch.ElapsedMilliseconds < 400)
            {
            }
        }
    }
}
