using System.Runtime.InteropServices;

using NUnit.Framework;

using UnityMCP.Editor.Core;

namespace UnityMCP.Editor.Tests
{
    /// <summary>
    /// Dialog handling: pressing a real dialog's button, how a button text is matched, what the
    /// running-call notice says, and when a quiet main thread counts as stalled.
    /// </summary>
    [TestFixture]
    internal sealed class EditorDialogsTests
    {
        private static EditorDialogs.DialogInfo SaveDialog(string message = "Do you want to save the changes you made in the scenes?")
        {
            return new EditorDialogs.DialogInfo
            {
                Handle = "1234",
                Title = "Scene(s) Have Been Modified",
                Message = message,
                Buttons = new[] { "Save", "Don't Save", "Cancel" },
            };
        }

        [Test]
        public void SupportFollowsThePlatform()
        {
            Assert.That(EditorDialogs.IsSupported, Is.EqualTo(RuntimeInformation.IsOSPlatform(OSPlatform.Windows)));
        }

        [Test]
        public void ListingNeverThrowsAndNeedsNoDialog()
        {
            // Nothing modal is up while the tests run, so an empty array is the expected answer.
            Assert.That(EditorDialogs.List(), Is.Empty);
        }

        [Test]
        public void PressingAnUnknownHandleFindsNoDialog()
        {
            Assert.That(EditorDialogs.Press("0", "Cancel"), Is.EqualTo(EditorDialogs.PressOutcome.NoDialog));
            Assert.That(EditorDialogs.Press("not-a-number", "Cancel"), Is.EqualTo(EditorDialogs.PressOutcome.NoDialog));
            Assert.That(EditorDialogs.Press("1", "Cancel"), Is.EqualTo(EditorDialogs.PressOutcome.NoDialog));
        }

        // A message box's buttons are worded in the Windows display language, so they are picked by position.
        [TestCase(1, 2)]
        [TestCase(0, 1)]
        public void PressingAButtonClosesTheDialogWithThatAnswer(int button, int answer)
        {
            if (!EditorDialogs.IsSupported)
            {
                Assert.Ignore("Dialogs are Windows windows.");
            }

            var title = "McpPressTest " + System.Guid.NewGuid().ToString("N");
            var result = 0;
            var thread = new System.Threading.Thread(() => result = MessageBox(System.IntPtr.Zero, "body", title, MbOkCancel)) { IsBackground = true };
            thread.Start();
            try
            {
                var dialog = WaitForDialog(title);

                Assert.That(EditorDialogs.Press(dialog.Handle, "Nope"), Is.EqualTo(EditorDialogs.PressOutcome.NoButton));
                Assert.That(dialog.Buttons, Has.Length.EqualTo(2));
                Assert.That(EditorDialogs.Press(dialog.Handle, dialog.Buttons[button]), Is.EqualTo(EditorDialogs.PressOutcome.Closed));
                Assert.That(thread.Join(5000), Is.True);
                Assert.That(result, Is.EqualTo(answer));
            }
            finally
            {
                foreach (var left in EditorDialogs.List())
                {
                    if (left.Title == title && left.Buttons.Length > 0)
                    {
                        EditorDialogs.Press(left.Handle, left.Buttons[left.Buttons.Length - 1]);
                    }
                }
            }
        }

        private static EditorDialogs.DialogInfo WaitForDialog(string title)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < 5000)
            {
                foreach (var dialog in EditorDialogs.List())
                {
                    if (dialog.Title == title)
                    {
                        return dialog;
                    }
                }

                System.Threading.Thread.Sleep(50);
            }

            Assert.Fail($"The dialog \"{title}\" never appeared.");
            return null;
        }

        private const uint MbOkCancel = 0x00000001;

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int MessageBox(System.IntPtr owner, string text, string caption, uint type);

        [TestCase("&Cancel", "Cancel")]
        [TestCase("&Cancel", "cancel")]
        [TestCase("Cancel", "&Cancel")]
        [TestCase("&Don't Save", "don't save")]
        [TestCase("&Don't Save", "DON'T SAVE")]
        [TestCase("Yes", " yes ")]
        public void ButtonTextMatchesWithOrWithoutTheAccelerator(string windowText, string requested)
        {
            Assert.That(EditorDialogs.ButtonMatches(windowText, requested), Is.True);
        }

        [TestCase("&Save", "Don't Save")]
        [TestCase("&Cancel", "Cance")]
        [TestCase("&Cancel", "")]
        [TestCase("", "Cancel")]
        [TestCase(null, "Cancel")]
        public void ButtonTextDoesNotMatchAnotherButton(string windowText, string requested)
        {
            Assert.That(EditorDialogs.ButtonMatches(windowText, requested), Is.False);
        }

        [Test]
        public void DisplayTextDropsTheAccelerator()
        {
            Assert.That(EditorDialogs.DisplayText("&Don't Save"), Is.EqualTo("Don't Save"));
            Assert.That(EditorDialogs.DisplayText("Yes"), Is.EqualTo("Yes"));
            Assert.That(EditorDialogs.DisplayText(null), Is.EqualTo(string.Empty));
        }

        [Test]
        public void DialogNoticeNamesTitleMessageAndButtons()
        {
            var notice = MainThreadWatch.RunningNotice(SaveDialog(), 0, false);

            Assert.That(notice, Is.EqualTo(
                "The Editor is showing a dialog \"Scene(s) Have Been Modified\" " +
                "(Do you want to save the changes you made in the scenes?) with buttons Save / Don't Save / Cancel. " +
                "Nothing proceeds until it is answered; use editor_dialog_press or answer it in the Editor."));
        }

        [Test]
        public void DialogNoticeTrimsALongMessageAndFlattensLines()
        {
            var message = new string('x', 150) + "\r\n" + new string('y', 150);

            var notice = MainThreadWatch.RunningNotice(SaveDialog(message), 0, false);

            Assert.That(notice, Does.Contain("(" + new string('x', 150) + " " + new string('y', 49) + "...)"));
            Assert.That(notice, Does.Not.Contain("\n"));
        }

        [Test]
        public void DialogNoticeOmitsAnEmptyMessage()
        {
            var notice = MainThreadWatch.RunningNotice(SaveDialog(string.Empty), 0, false);

            Assert.That(notice, Does.StartWith("The Editor is showing a dialog \"Scene(s) Have Been Modified\" with buttons"));
        }

        [Test]
        public void UnitysOwnBusyWindowIsNotReportedAsSomethingToAnswer()
        {
            var busy = new EditorDialogs.DialogInfo
            {
                Handle = "1234",
                Title = "Hold on (busy for 19:30)...",
                Message = "Waiting for Unity's code to finish executing. Application.Message",
                Buttons = new[] { "Cancel", "Skip Transcoding" },
            };

            var notice = MainThreadWatch.RunningNotice(busy, 0, false);

            Assert.That(notice, Does.Contain("not a question waiting for an answer"));
            Assert.That(notice, Does.Contain("has to be restarted"));
            Assert.That(notice, Does.Not.Contain("editor_dialog_press"));
        }

        [Test]
        public void TheWindowIsRecognisedByItsMessageWhateverTheTitleSays()
        {
            var busy = new EditorDialogs.DialogInfo
            {
                Handle = "1234",
                Title = "Running managed callbacks",
                Message = "Waiting for Unity's code to finish executing. Application.Message",
                Buttons = new[] { "Cancel" },
            };

            Assert.That(MainThreadWatch.RunningNotice(busy, 0, false), Does.Contain("not a question waiting for an answer"));
        }

        [Test]
        public void UnitysProgressWindowIsNotReportedAsSomethingToAnswerEither()
        {
            var progress = new EditorDialogs.DialogInfo
            {
                Handle = "1234",
                Title = "Running managed callbacks",
                Message = string.Empty,
                Buttons = new[] { "Cancel", "Skip Transcoding" },
            };

            var notice = MainThreadWatch.RunningNotice(progress, 0, false);

            Assert.That(notice, Does.Contain("progress window rather than a question"));
            Assert.That(notice, Does.Not.Contain("editor_dialog_press"));
        }

        [Test]
        public void ADialogThatIsAQuestionStillSaysToAnswerIt()
        {
            Assert.That(
                MainThreadWatch.RunningNotice(SaveDialog(), 0, false),
                Does.Contain("use editor_dialog_press or answer it in the Editor"));
        }

        [TestCase(false, null, "starting")]
        [TestCase(false, "progress", "starting")]
        [TestCase(true, "progress", "busy")]
        [TestCase(true, null, "running")]
        public void HealthSaysRunningOnlyWhenACallWouldBeServed(bool hasRun, string blockedBy, string state)
        {
            Assert.That(MainThreadWatch.State(hasRun, blockedBy), Is.EqualTo(state));
        }

        [Test]
        public void OnlyALostConnectionCountsAsAClientDisconnect()
        {
            var socket = new System.Net.Sockets.SocketException(10054);

            Assert.That(McpHttpServer.IsClientDisconnect(new System.IO.IOException("write", socket)), Is.True);
            Assert.That(McpHttpServer.IsClientDisconnect(new System.IO.IOException("disk full")), Is.False);
            Assert.That(McpHttpServer.IsClientDisconnect(new System.InvalidOperationException("bug")), Is.False);
        }

        [Test]
        public void BlockedByNamesTheKindInOneWord()
        {
            var busy = new EditorDialogs.DialogInfo
            {
                Title = "Hold on (busy for 19:30)...",
                Message = "Waiting for Unity's code to finish executing. Application.Message",
                Buttons = new[] { "Cancel", "Skip Transcoding" },
            };
            var progress = new EditorDialogs.DialogInfo
            {
                Title = "Running managed callbacks",
                Message = string.Empty,
                Buttons = new[] { "Cancel", "Skip Transcoding" },
            };

            Assert.That(MainThreadWatch.BlockedBy(SaveDialog(), 0, false), Is.EqualTo("dialog"));
            Assert.That(MainThreadWatch.BlockedBy(SaveDialog(), 30_000, false), Is.EqualTo("dialog"));
            Assert.That(MainThreadWatch.BlockedBy(busy, 0, false), Is.EqualTo("call"));
            Assert.That(MainThreadWatch.BlockedBy(progress, 0, false), Is.EqualTo("progress"));
            Assert.That(MainThreadWatch.BlockedBy(null, 7400, false), Is.EqualTo("stalled"));
            Assert.That(MainThreadWatch.BlockedBy(null, 5000, false), Is.Null);
            Assert.That(MainThreadWatch.BlockedBy(null, 0, false), Is.Null);
        }

        [Test]
        public void DialogWinsOverAStall()
        {
            var notice = MainThreadWatch.RunningNotice(SaveDialog(), 30_000, false);

            Assert.That(notice, Does.StartWith("The Editor is showing a dialog"));
            Assert.That(notice, Does.Not.Contain("has been busy"));
        }

        [Test]
        public void StallNoticeAppearsOnlyAboveFiveSeconds()
        {
            Assert.That(MainThreadWatch.RunningNotice(null, 0, false), Is.Null);
            Assert.That(MainThreadWatch.RunningNotice(null, 5000, false), Is.Null);
            Assert.That(MainThreadWatch.RunningNotice(null, 7400, false), Does.StartWith("The Editor main thread has been busy for 7 s."));
        }

        [Test]
        public void AStallInsideACallIsNamedAsThatCall()
        {
            var notice = MainThreadWatch.RunningNotice(null, 7400, true);

            Assert.That(notice, Does.Contain("inside a tool call for 7 s"));
            Assert.That(notice, Does.Not.Contain("dialog"));
            Assert.That(MainThreadWatch.BlockedBy(null, 7400, true), Is.EqualTo("call"));
            Assert.That(MainThreadWatch.BlockedBy(null, 5000, true), Is.Null);
            Assert.That(MainThreadWatch.BlockedBy(SaveDialog(), 7400, true), Is.EqualTo("dialog"));
        }

        [Test]
        public void TheDispatcherSaysWhetherItIsInsideAnItem()
        {
            var dispatcher = new McpMainThreadDispatcher();
            var inside = false;
            dispatcher.Submit(() =>
            {
                inside = dispatcher.IsRunningWork;
                throw new System.InvalidOperationException("boom");
            });

            Assert.That(dispatcher.IsRunningWork, Is.False);

            dispatcher.Pump();

            Assert.That(inside, Is.True);
            Assert.That(dispatcher.IsRunningWork, Is.False, "A failing item ends too.");
        }

        [Test]
        public void StallIsZeroWhileNothingWaitsOrTheGapIsATick()
        {
            var now = 10_000L * System.TimeSpan.TicksPerMillisecond;
            var watch = new MainThreadWatch(() => now);

            Assert.That(watch.StalledMs(true), Is.Zero, "Never pumped yet.");

            watch.MarkPumped();
            now += 500 * System.TimeSpan.TicksPerMillisecond;

            Assert.That(watch.StalledMs(true), Is.Zero, "Within the Editor's own background tick.");

            now += 600 * System.TimeSpan.TicksPerMillisecond;

            Assert.That(watch.StalledMs(true), Is.EqualTo(1100));
            Assert.That(watch.StalledMs(false), Is.Zero, "An idle main thread is not a stall.");

            watch.MarkPumped();

            Assert.That(watch.StalledMs(true), Is.Zero);
        }

        [Test]
        public void PumpingTheDispatcherMarksTheWatch()
        {
            var now = 10_000L * System.TimeSpan.TicksPerMillisecond;
            var watch = new MainThreadWatch(() => now);
            var dispatcher = new McpMainThreadDispatcher { Pumped = watch.MarkPumped };

            dispatcher.Pump();
            now += 3000 * System.TimeSpan.TicksPerMillisecond;

            Assert.That(watch.StalledMs(true), Is.EqualTo(3000));

            dispatcher.Pump();

            Assert.That(watch.StalledMs(true), Is.Zero);
        }
    }
}
