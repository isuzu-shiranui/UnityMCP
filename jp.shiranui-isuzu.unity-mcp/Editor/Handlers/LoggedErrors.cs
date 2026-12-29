using System;
using System.Collections.Generic;
using System.Linq;

using UnityEngine;

namespace UnityMCP.Editor.Handlers
{
    /// <summary>
    /// Counts the errors and exceptions logged on any thread until it is disposed. Code that throws
    /// leaves out the rest of its work, which reads as a faster frame.
    /// </summary>
    internal sealed class LoggedErrors : IDisposable
    {
        private const int MaxMessages = 100;
        private const int MaxLength = 200;

        private readonly Dictionary<string, int> messages = new(StringComparer.Ordinal);
        private int count;

        public LoggedErrors()
        {
            Application.logMessageReceivedThreaded += this.Receive;
        }

        public int Count
        {
            get
            {
                lock (this.messages)
                {
                    return this.count;
                }
            }
        }

        /// <summary>The first line of each message with how often it came. Messages past the first hundred are only in <see cref="Count"/>.</summary>
        public IReadOnlyDictionary<string, int> Messages
        {
            get
            {
                lock (this.messages)
                {
                    return this.messages.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
                }
            }
        }

        public void Dispose()
        {
            Application.logMessageReceivedThreaded -= this.Receive;
        }

        private void Receive(string message, string stackTrace, LogType type)
        {
            if (type is LogType.Log or LogType.Warning)
            {
                return;
            }

            var end = message.IndexOf('\n');
            var line = (end < 0 ? message : message.Substring(0, end)).Trim();
            line = line.Length > MaxLength ? line.Substring(0, MaxLength) : line;

            lock (this.messages)
            {
                this.count++;

                if (this.messages.TryGetValue(line, out var seen))
                {
                    this.messages[line] = seen + 1;
                }
                else if (this.messages.Count < MaxMessages)
                {
                    this.messages[line] = 1;
                }
            }
        }
    }
}
