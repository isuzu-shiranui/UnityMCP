using System;
using System.Text.RegularExpressions;
using System.Threading;

using NUnit.Framework;

using UnityEngine;
using UnityEngine.TestTools;

using UnityMCP.Editor.Handlers;

namespace UnityMCP.Editor.Tests
{
    public sealed class LoggedErrorsTests
    {
        [Test]
        public void ErrorsOfEveryThreadAreCountedByTheirFirstLine()
        {
            LogAssert.Expect(LogType.Error, new Regex("^broken"));
            LogAssert.Expect(LogType.Error, new Regex("^broken"));
            LogAssert.Expect(LogType.Exception, new Regex("off the path"));

            using var errors = new LoggedErrors();
            Debug.Log("fine");
            Debug.LogWarning("careful");
            Debug.LogError("broken\nat 1");

            var thread = new Thread(() => Debug.LogError("broken\nat 2"));
            thread.Start();
            thread.Join();

            Debug.LogException(new InvalidOperationException("off the path"));

            Assert.That(errors.Count, Is.EqualTo(3));
            Assert.That(errors.Messages["broken"], Is.EqualTo(2));
            Assert.That(errors.Messages, Has.Count.EqualTo(2));
        }

        [Test]
        public void NothingIsCountedAfterTheEnd()
        {
            LogAssert.Expect(LogType.Error, "late");
            var errors = new LoggedErrors();
            errors.Dispose();
            Debug.LogError("late");

            Assert.That(errors.Count, Is.Zero);
        }
    }
}
