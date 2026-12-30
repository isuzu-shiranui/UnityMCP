using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Text;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

using Newtonsoft.Json.Linq;

using NUnit.Framework;

using UnityMCP.Editor.Handlers;

namespace UnityMCP.Editor.Tests
{
    /// <summary>
    /// Covers <see cref="CodeExecutor"/>, the highest-traffic and least constrained tool in
    /// the package. These run in the Editor because compilation needs the live assembly set.
    /// </summary>
    [TestFixture]
    internal sealed class CodeExecutorTests
    {
        private static JObject Run(string code)
        {
            return CodeExecutor.Execute(new JObject { ["code"] = code });
        }

        private static string Base64(string code)
        {
            return Convert.ToBase64String(new UTF8Encoding(false).GetBytes(code));
        }

        private static List<MetadataReference> RefreshReferences()
        {
            const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;
            typeof(CodeExecutor).GetMethod("EnsureReferences", flags).Invoke(null, null);
            return (List<MetadataReference>)typeof(CodeExecutor).GetField("cachedReferences", flags).GetValue(null);
        }

        [Test]
        public void CompileErrorsPointIntoTheOriginalSnippet()
        {
            var result = Run("var ok = 1;\n    MissingSymbol();");
            Assert.That((string)result["error"], Does.Contain("line 2, column 5:"));
            result = CodeExecutor.Execute("var ok = 1;\n    MissingSymbol();", new JObject());
            Assert.That((string)result["error"], Does.Contain("line 2, column 5:"));
        }

        [Test]
        public void IncompleteSyntaxReportsTheSnippetEnd()
        {
            var result = Run("if (true) {");
            Assert.That((string)result["error"], Does.Contain("line 1, column 12:"));
        }

        [Test]
        public void HelpersCompileAndResolveInactiveIndexedObjects()
        {
            var result = Run(@"
var root = new GameObject(""SnippetRoot"");
try {
    var first = new GameObject(""Twin""); first.transform.SetParent(root.transform);
    var second = new GameObject(""Twin""); second.transform.SetParent(root.transform); second.SetActive(false);
    var path = McpSnippet.PathOf(second);
    return path == ""/SnippetRoot/Twin[1]"" && McpSnippet.Find(path) == second
        && McpSnippet.All<GameObject>(true).Contains(second) && !McpSnippet.All<GameObject>().Contains(second)
        && !string.IsNullOrEmpty(McpSnippet.IdOf(second))
        && SceneManager.GetActiveScene().IsValid() && typeof(EditorSceneManager) != null;
} finally { Object.DestroyImmediate(root); }");
            Assert.That(result["error"], Is.Null, result.ToString());
            Assert.That((bool)result["returnValue"], Is.True);
        }

        [Test]
        public void ReturnsAScalarValue()
        {
            var result = Run("return 1 + 1;");

            Assert.That(result["error"], Is.Null, (string)result["error"]);
            Assert.That(result["returnValue"].Value<int>(), Is.EqualTo(2));
        }

        [Test]
        public void ReturnsNullWithoutAReturnStatement()
        {
            var result = Run("var unused = 1;");

            Assert.That(result["error"], Is.Null);
            Assert.That(result["returnValue"], Is.Null);
        }

        [Test]
        public void SerializesCollectionsStructurally()
        {
            // ToString() on the return value would give
            // "System.Collections.Generic.List`1[System.String]" and tell the caller nothing.
            var result = Run("return new System.Collections.Generic.List<string> { \"a\", \"b\" };");

            Assert.That(result["error"], Is.Null, (string)result["error"]);
            Assert.That(result["returnValue"].Type, Is.EqualTo(JTokenType.Array));
            Assert.That(result["returnValue"].ToObject<string[]>(), Is.EqualTo(new[] { "a", "b" }));
        }

        [Test]
        public void SerializesObjectsWithCamelCaseKeys()
        {
            var result = Run("return new { FirstName = \"x\", ItemCount = 3 };");

            Assert.That(result["error"], Is.Null, (string)result["error"]);
            Assert.That(result["returnValue"]["firstName"].Value<string>(), Is.EqualTo("x"));
            Assert.That(result["returnValue"]["itemCount"].Value<int>(), Is.EqualTo(3));
        }

        [Test]
        public void CapturesDebugLogOutput()
        {
            var result = Run("UnityEngine.Debug.Log(\"hello from snippet\"); return 1;");

            Assert.That(result["output"].Value<string>(), Does.Contain("hello from snippet"));
        }

        [Test]
        public void CountsALogLineThatRepeatsInARow()
        {
            var result = Run("for (var i = 0; i < 3; i++) Debug.Log(\"same\"); Debug.Log(\"other\"); Debug.Log(\"same\"); Debug.Log(\"same\"); return 1;");

            Assert.That(
                result["output"].Value<string>().Replace("\r\n", "\n"),
                Is.EqualTo("[Log] same (x3)\n[Log] other\n[Log] same (x2)"));
        }

        [Test]
        public void AcceptsBase64EncodedCode()
        {
            // Base64 exists so a snippet cannot be corrupted by the JSON escaping layers it
            // passes through on the way in.
            var result = CodeExecutor.Execute(new JObject
            {
                ["code_base64"] = Base64("return \"round tripped\";"),
            });

            Assert.That(result["error"], Is.Null, (string)result["error"]);
            Assert.That(result["returnValue"].Value<string>(), Is.EqualTo("round tripped"));
        }

        [Test]
        public void Base64SurvivesEscapeHeavyCode()
        {
            // The snippet declares a literal full of escapes. Compiling it must produce the
            // same string this test would, which is only true if every backslash arrived
            // intact — the thing base64 is here to guarantee.
            var code = "var s = \"line1\\nline2\\ttabbed\\\\backslash\"; return s.Length;";
            var expectedLength = "line1\nline2\ttabbed\\backslash".Length;

            var viaBase64 = CodeExecutor.Execute(new JObject { ["code_base64"] = Base64(code) });

            Assert.That(viaBase64["error"], Is.Null, (string)viaBase64["error"]);
            Assert.That(viaBase64["returnValue"].Value<int>(), Is.EqualTo(expectedLength));
        }

        [Test]
        public void RejectsMalformedBase64()
        {
            var result = CodeExecutor.Execute(new JObject { ["code_base64"] = "not base64!!!" });

            Assert.That(result["error"].Value<string>(), Does.Contain("base64"));
        }

        [Test]
        public void Base64TakesPrecedenceOverPlainCode()
        {
            var result = CodeExecutor.Execute(new JObject
            {
                ["code"] = "return \"plain\";",
                ["code_base64"] = Base64("return \"encoded\";"),
            });

            Assert.That(result["returnValue"].Value<string>(), Is.EqualTo("encoded"));
        }

        [Test]
        public void MissingCodeIsAnError()
        {
            var result = CodeExecutor.Execute(new JObject());

            Assert.That(result["error"], Is.Not.Null);
        }

        [Test]
        public void CompilationErrorsAreReported()
        {
            var result = Run("this is not C#;");

            Assert.That(result["error"].Value<string>(), Does.StartWith("Compilation failed:"));
        }

        [Test]
        public void RuntimeErrorsAreReported()
        {
            var result = Run("throw new System.InvalidOperationException(\"deliberate\");");

            Assert.That(result["error"].Value<string>(), Does.Contain("deliberate"));
            Assert.That(result["error"].Value<string>(), Does.StartWith("Runtime error:"));
        }

        [Test]
        public void RepeatedSnippetsReuseTheCompiledAssembly()
        {
            // Every compilation loads an assembly that .NET cannot unload, so re-running the
            // same snippet must not produce a new one.
            var code = $"return \"cache probe {Guid.NewGuid():N}\";";

            var before = AppDomain.CurrentDomain.GetAssemblies().Length;
            var first = Run(code);
            var afterFirst = AppDomain.CurrentDomain.GetAssemblies().Length;
            var second = Run(code);
            var afterSecond = AppDomain.CurrentDomain.GetAssemblies().Length;

            Assert.That(first["returnValue"].Value<string>(), Is.EqualTo(second["returnValue"].Value<string>()));
            Assert.That(afterFirst, Is.GreaterThan(before), "The first run should compile.");
            Assert.That(afterSecond, Is.EqualTo(afterFirst), "The second run must not compile again.");
        }

        [Test]
        public void CompletedTaskValueIsUnwrapped()
        {
            var result = Run("return System.Threading.Tasks.Task.FromResult(41 + 1);");

            Assert.That(result["error"], Is.Null, (string)result["error"]);
            Assert.That(result["returnValue"].Value<int>(), Is.EqualTo(42));
        }

        [Test]
        public void UnityObjectsAreSummarisedNotExpanded()
        {
            var result = Run(
                "var go = new UnityEngine.GameObject(\"CodeExecutorProbe\"); " +
                "UnityEngine.Object.DestroyImmediate(go); " +
                "return new UnityEngine.Material(UnityEngine.Shader.Find(\"Unlit/Color\"));");

            Assert.That(result["error"], Is.Null, (string)result["error"]);
            Assert.That(result["returnValue"]["type"].Value<string>(), Is.EqualTo("Material"));
        }

        [Test]
        public void UnityValuesInsideAReturnedObjectAreWrittenAsTheirData()
        {
            // Color.linear returns a new Color, so following the properties of a colour that is not
            // pure black or white never ends, and the stack overflow closes the Editor.
            var result = Run(
                "return new { tint = new UnityEngine.Color(0.04f, 0.04f, 0.05f), position = UnityEngine.Vector3.one, " +
                "shader = UnityEngine.Shader.Find(\"Unlit/Color\") };");

            Assert.That(result["error"], Is.Null, (string)result["error"]);
            Assert.That(result["returnValue"]["tint"]["b"].Value<float>(), Is.EqualTo(0.05f));
            Assert.That(result["returnValue"]["position"]["z"].Value<float>(), Is.EqualTo(1f));
            Assert.That(result["returnValue"]["shader"]["type"].Value<string>(), Is.EqualTo("Shader"));
        }

        [Test]
        public void AValueThatNestsWithoutEndIsRefusedRatherThanFollowed()
        {
            // Every level is a new object, so the serializer's reference loop check never matches.
            var result = Run(
                "System.Collections.Generic.IEnumerable<object> Nest() { yield return Nest(); } return Nest();");

            Assert.That(result["error"], Is.Null, (string)result["error"]);
            Assert.That(result["returnValue"].Value<string>(), Does.Contain("not serializable"));
        }

        [Test]
        public void LoadingDistinctSnippetsDoesNotInvalidateReferences()
        {
            var first = Run($"return \"reference cache {Guid.NewGuid():N}\";");
            Assert.That(first["error"], Is.Null, first.ToString());
            var references = RefreshReferences();
            var originalReferences = references.ToArray();
            var assembliesBefore = AppDomain.CurrentDomain.GetAssemblies();

            var second = Run($"return \"reference cache {Guid.NewGuid():N}\";");

            Assert.That(second["error"], Is.Null, second.ToString());
            var addedAssemblies = AppDomain.CurrentDomain.GetAssemblies().Except(assembliesBefore).ToArray();
            Assert.That(addedAssemblies, Is.Not.Empty);
            Assert.That(addedAssemblies.All(a => !a.IsDynamic && string.IsNullOrEmpty(a.Location)), Is.True);
            Assert.That(RefreshReferences(), Is.SameAs(references));
            Assert.That(references.Count, Is.EqualTo(originalReferences.Length));
            for (var i = 0; i < originalReferences.Length; i++)
            {
                Assert.That(references[i], Is.SameAs(originalReferences[i]));
            }
        }

        [Test]
        public void DynamicAssembliesDoNotInvalidateReferences()
        {
            var references = RefreshReferences();
            var assembly = AssemblyBuilder.DefineDynamicAssembly(
                new AssemblyName("ReferenceCacheDynamic_" + Guid.NewGuid().ToString("N")),
                AssemblyBuilderAccess.Run);
            assembly.DefineDynamicModule("Main");

            Assert.That(RefreshReferences(), Is.SameAs(references));
        }

        [Test]
        public void NewFileBackedAssemblyIsReferencedWithoutReplacingExistingReferences()
        {
            var typeName = "ReferenceCacheProbe_" + Guid.NewGuid().ToString("N");
            var compilation = CSharpCompilation.Create(
                typeName,
                new[] { CSharpSyntaxTree.ParseText($"public static class {typeName} {{ public static int Value => 42; }}") },
                new[] { MetadataReference.CreateFromFile(typeof(object).Assembly.Location) },
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
            using var stream = new MemoryStream();
            var emitted = compilation.Emit(stream);
            Assert.That(emitted.Success, Is.True, string.Join("\n", emitted.Diagnostics));

            // Loaded assemblies and metadata mappings can keep the DLL in use until a domain reload.
            var path = Path.Combine(UnityEngine.Application.temporaryCachePath, typeName + ".dll");
            File.WriteAllBytes(path, stream.ToArray());
            var originalReferences = RefreshReferences().Cast<PortableExecutableReference>()
                .ToDictionary(r => r.FilePath, StringComparer.Ordinal);
            var assembly = Assembly.LoadFrom(path);
            Assert.That(originalReferences.ContainsKey(assembly.Location), Is.False);

            var result = Run($"return {typeName}.Value;");

            Assert.That(result["error"], Is.Null, result.ToString());
            Assert.That(result["returnValue"].Value<int>(), Is.EqualTo(42));
            var references = RefreshReferences().Cast<PortableExecutableReference>()
                .ToDictionary(r => r.FilePath, StringComparer.Ordinal);
            Assert.That(references.ContainsKey(assembly.Location), Is.True);
            foreach (var entry in originalReferences)
            {
                Assert.That(references[entry.Key], Is.SameAs(entry.Value), entry.Key);
            }
        }

        /// <summary>
        /// The exception that happened, not the wrapper around the wrapper.
        /// </summary>
        /// <remarks>
        /// A snippet reaches Unity's internals by reflection as often as this executor reaches
        /// the snippet, so unwrapping one layer left the reply saying "Exception has been thrown
        /// by the target of an invocation" — the wrapper's own message, which names nothing. The
        /// cause behind one of those was a settings file that would not parse.
        /// </remarks>
        [Test]
        public void AnExceptionThrownThroughReflectionIsReportedByItsCause()
        {
            var result = Run(
                "typeof(System.IO.File).GetMethod(\"ReadAllText\", new[] { typeof(string) })" +
                ".Invoke(null, new object[] { \"H:/no/such/file/at/all.txt\" }); return 0;");

            var error = (string)result["error"];

            Assert.That(error, Is.Not.Null, "the call has to fail");
            Assert.That(error, Does.Not.Contain("target of an invocation"),
                "that is the wrapper talking about itself");
            Assert.That(error, Does.Contain("all.txt").IgnoreCase,
                "the reply has to name what could not be found");
        }
    }
}
