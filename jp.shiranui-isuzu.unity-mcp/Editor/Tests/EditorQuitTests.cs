using System.Linq;

using NUnit.Framework;

using UnityEditor;
using UnityEditor.SceneManagement;

using UnityEngine;

using UnityMCP.Editor.Core;
using UnityMCP.Editor.Handlers;

namespace UnityMCP.Editor.Tests
{
    /// <summary>Closing never throws work away unasked, and a headless Editor is told apart from other batchmode ones.</summary>
    [TestFixture]
    internal sealed class EditorQuitTests
    {
        [SetUp]
        [TearDown]
        public void EmptyScene() => EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

        [Test]
        public void AnUnsavedSceneIsNamedAndStopsTheClose()
        {
            Assert.That(EditorQuit.UnsavedWork().Where(work => work.Contains("scene")), Is.Empty);

            new GameObject("Unsaved");
            EditorSceneManager.MarkAllScenesDirty();

            Assert.That(EditorQuit.UnsavedWork(), Has.Some.Contains("scene 'Untitled'"));
            var refusal = Assert.Throws<McpToolException>(() => EditorQuit.Request(discard: false));
            Assert.That(refusal.Message, Does.Contain("scene 'Untitled'"));
            Assert.That(FrameSequencer.IsRunning("editor_quit"), Is.False);
        }

        [Test]
        public void AWindowWithUnsavedChangesIsNamed()
        {
            var window = ScriptableObject.CreateInstance<UnsavedWindow>();

            try
            {
                window.titleContent = new GUIContent("Draft");
                window.Mark(true);
                Assert.That(EditorQuit.UnsavedWork(), Has.Some.Contains("window 'Draft'"));
            }
            finally
            {
                window.Mark(false);
                Object.DestroyImmediate(window);
            }
        }

        [TestCase("", false)]
        [TestCase("not json", false)]
        [TestCase("{\"status\":\"completed\"}", false)]
        [TestCase("{\"status\":\"running\"}", true)]
        public void OnlyARunningTestRunCounts(string snapshot, bool active) =>
            Assert.That(EditorQuit.IsTestRunActive(snapshot), Is.EqualTo(active));

        [TestCase(false, false, false, false)]
        [TestCase(true, false, false, true)]
        [TestCase(true, true, false, false)]
        [TestCase(true, true, true, true)]
        [TestCase(false, false, true, true)]
        public void OnlyAnEditorOpenedHeadlessServesInBatchmode(bool batch, bool headless, bool worker, bool skipped)
        {
            var args = new[] { "Unity", headless ? McpEditorInitializer.HeadlessArgument : "-quit", worker ? "AssetImportWorker0" : "-x" };

            Assert.That(McpEditorInitializer.ShouldSkipServer(batch, args), Is.EqualTo(skipped));
        }

        [Test]
        public void AFrameRestsOnlyForWhatIsLeftOfIt()
        {
            Assert.That(HeadlessPacer.Rest(busy: false, elapsedMs: 0), Is.EqualTo(HeadlessPacer.FrameMs));
            Assert.That(HeadlessPacer.Rest(busy: false, elapsedMs: 10), Is.EqualTo(HeadlessPacer.FrameMs - 10));
            Assert.That(HeadlessPacer.Rest(busy: false, elapsedMs: 500), Is.Zero);
            Assert.That(HeadlessPacer.Rest(busy: true, elapsedMs: 0), Is.Zero);
        }

        private sealed class UnsavedWindow : EditorWindow
        {
            public void Mark(bool unsaved) => this.hasUnsavedChanges = unsaved;
        }
    }
}
