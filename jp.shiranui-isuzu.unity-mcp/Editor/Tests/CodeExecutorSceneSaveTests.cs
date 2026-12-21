using System;
using System.Collections;
using System.IO;

using Newtonsoft.Json.Linq;

using NUnit.Framework;

using UnityEditor;
using UnityEditor.SceneManagement;

using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

using UnityMCP.Editor.Handlers;

namespace UnityMCP.Editor.Tests
{
    /// <summary>
    /// A snippet that saves its scene leaves it saved, and is told when a later change left it unsaved.
    /// </summary>
    /// <remarks>
    /// Unity marks the scene dirty for an <c>Undo.RecordObject</c> change a few Editor updates after
    /// the snippet returns, so each check waits frames before reading <c>isDirty</c>.
    /// </remarks>
    [TestFixture]
    internal sealed class CodeExecutorSceneSaveTests
    {
        private const int SettleFrames = 30;

        private string folder;

        [SetUp]
        public void SetUp()
        {
            this.folder = "Assets/__McpSnippetSave_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", Path.GetFileName(this.folder));
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            new GameObject("SnippetSaveTarget").AddComponent<Light>();
            Assert.That(EditorSceneManager.SaveScene(scene, this.folder + "/Open.unity"), Is.True);
        }

        [TearDown]
        public void TearDown()
        {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            AssetDatabase.DeleteAsset(this.folder);
        }

        private static JObject Run(string code) => CodeExecutor.Execute(new JObject { ["code"] = code });

        private static IEnumerator Settle()
        {
            for (var frame = 0; frame < SettleFrames; frame++)
            {
                yield return null;
            }
        }

        [UnityTest]
        public IEnumerator RecordedChangeSavedInTheSnippetStaysSaved()
        {
            var result = Run("var s = SceneManager.GetActiveScene(); var light = GameObject.Find(\"SnippetSaveTarget\").GetComponent<Light>(); "
                + "Undo.RecordObject(light, \"probe\"); light.intensity = 5f; EditorSceneManager.SaveScene(s); return 0;");
            Assert.That(result["error"], Is.Null, result.ToString());
            Assert.That(result["unsavedScenes"], Is.Null);
            yield return Settle();
            Assert.That(SceneManager.GetActiveScene().isDirty, Is.False);
        }

        [UnityTest]
        public IEnumerator ChangeRecordedAfterTheSaveIsReported()
        {
            var result = Run("var s = SceneManager.GetActiveScene(); EditorSceneManager.SaveScene(s); "
                + "var light = GameObject.Find(\"SnippetSaveTarget\").GetComponent<Light>(); Undo.RecordObject(light, \"probe\"); light.intensity = 6f; return 0;");
            Assert.That(result["error"], Is.Null, result.ToString());
            Assert.That((string)result["unsavedScenes"]?[0], Is.EqualTo(SceneManager.GetActiveScene().path));
            yield return Settle();
            Assert.That(SceneManager.GetActiveScene().isDirty, Is.True);
        }

        [Test]
        public void SnippetThatSavesNothingReportsNothing()
        {
            var result = Run("var light = GameObject.Find(\"SnippetSaveTarget\").GetComponent<Light>(); Undo.RecordObject(light, \"probe\"); light.intensity = 7f; return 0;");
            Assert.That(result["unsavedScenes"], Is.Null);
        }
    }
}
