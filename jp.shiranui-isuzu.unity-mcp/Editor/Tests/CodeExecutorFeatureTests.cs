using System;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityMCP.Editor.Core;
using UnityMCP.Editor.Handlers;

namespace UnityMCP.Editor.Tests
{
    [TestFixture]
    internal sealed class CodeExecutorFeatureTests
    {
        private const string Probe = "UnityMCP.Editor.Tests.CodeExecutorFeatureProbe";

        [SetUp]
        public void SetUp() => CodeExecutorFeatureProbe.Visited = 0;

        private static JObject Run(string code) => CodeExecutor.Execute(new JObject { ["code"] = code });

        [Test]
        public void EmptyEnvelopeFieldsAreDroppedButReturnValuesAreKept()
        {
            Assert.That(Run("return new int[0];")["returnValue"], Is.TypeOf<JArray>());
            Assert.That(Run("return new { a = \"\", b = (string)null };")["returnValue"]["a"], Is.Not.Null);
            Assert.That(Run("return 3;")["output"], Is.Null);
            Assert.That(CodeExecutor.RuntimeError(new Exception("probe"), "")["output"], Is.Null);
        }

        [Test]
        public void HintsIncludeMemberSignaturesAndUniqueQualifiedTypes()
        {
            var error = (string)Run("return Mathf.Abss(1f);")["error"];
            Assert.That(error, Does.Contain("Hint:").And.Contain("Abs(").And.Contain("float"));
            error = (string)Run("return typeof(StringBuilder);")["error"];
            Assert.That(error, Does.Contain("global::System.Text.StringBuilder"));
        }

        [Test]
        public void AmbiguousAndUnrelatedNamesHaveNoHint()
        {
            Assert.That((string)Run("return typeof(ExecuteCodeAmbiguousType);")["error"], Does.Not.Contain("Hint:"));
            Assert.That((string)Run("return Mathf.UnrelatedUnknownMember;")["error"], Does.Not.Contain("Hint:"));
        }

        [Test]
        public void ObsoleteErrorIncludesAttributeMessage()
        {
            var error = (string)Run($"return {Probe}.Removed();")["error"];
            Assert.That(error, Does.Contain("Hint: Use Replacement()."));
        }

        [Test]
        public void ErrorsAreLimitedByLineAndTotal()
        {
            const string code = "MissingA(); MissingB();\nMissingC();\nMissingD();\nMissingE();";
            var error = (string)Run(code)["error"];
            Assert.That(error.Split(new[] { "line " }, StringSplitOptions.None).Length - 1, Is.EqualTo(3));
            Assert.That(error, Does.Contain("2 more errors."));
        }

        [TestCase("return {0}.PrivateValue;", 20)]
        [TestCase("return {0}.PrivateMethod(7);", 7)]
        [TestCase("var derived = new {0}Derived(); return derived.hidden;", 5)]
        [TestCase("Func<int> later = () => {0}.PrivateMethod(3); await McpSnippet.NextFrame(); return later();", 3)]
        public void NonPublicMembersAreCalledDirectly(string code, int expected)
        {
            var result = Run(code.Replace("{0}", Probe));

            if (result is DeferredToolResult)
            {
                Assert.Pass("Compiled and started; the frame it waits for comes after the test.");
            }

            Assert.That(result["error"], Is.Null, result.ToString());
            Assert.That((int)result["returnValue"], Is.EqualTo(expected));
        }

        [Test]
        public void InternalsOfUnityAreCalledDirectly()
        {
            var result = Run("var go = new GameObject(\"probe\"); var angles = go.transform.GetLocalEulerAngles(RotationOrder.OrderXYZ); Object.DestroyImmediate(go); return angles.x;");
            Assert.That(result["error"], Is.Null, result.ToString());
            Assert.That((float)result["returnValue"], Is.Zero);
        }

        [Test]
        public void AMistakeBesideANonPublicMemberIsTheOnlyError()
        {
            var error = (string)Run($"var a = {Probe}.PrivateValue;\nreturn Mathf.UnrelatedUnknownMember;")["error"];
            Assert.That(error, Does.Contain("line 2").And.Not.Contain("line 1,"));
        }

        [Test]
        public void CompletedVoidAsyncTaskHasNoSerializedImplementationValue()
        {
            var result = Run("return new Func<Task>(async () => { await Task.CompletedTask; })();");
            Assert.That(result["error"], Is.Null, result.ToString());
            Assert.That(result["returnValue"], Is.Null);
        }

        [Test]
        public void CancelledGenericTaskAndFaultedTaskHaveNotes()
        {
            var result = Run("return Task.FromCanceled<int>(new System.Threading.CancellationToken(true));");
            Assert.That(result["error"], Is.Null);
            Assert.That((string)result["note"], Does.Contain("cancelled"));
            result = Run("return Task.FromException<int>(new InvalidOperationException(\"probe failure\"));");
            Assert.That((string)result["note"], Does.Contain("System.InvalidOperationException").And.Contain("probe failure"));
        }

        [Test]
        public void DestroyedTopLevelUnityObjectIsNull()
        {
            var result = Run("var go = new GameObject(); Object.DestroyImmediate(go); return go;");
            Assert.That(result["error"], Is.Null, result.ToString());
            Assert.That(result["returnValue"].Type, Is.EqualTo(JTokenType.Null));
        }

        [TestCase(0)]
        [TestCase(200)]
        [TestCase(201)]
        public void EnumerationIsExhaustedButOutputIsLimited(int count)
        {
            var result = Run($"return Enumerable.Range(0, {count}).Select(value => {{ {Probe}.Visited++; return value; }});");
            Assert.That(result["error"], Is.Null, result.ToString());
            Assert.That(CodeExecutorFeatureProbe.Visited, Is.EqualTo(count));
            var value = result["returnValue"];
            if (count > 200)
            {
                Assert.That(value["items"].Count(), Is.EqualTo(200));
                Assert.That((int)value["totalCount"], Is.EqualTo(count));
                Assert.That((bool)value["truncated"], Is.True);
            }
            else Assert.That(((JArray)value).Count, Is.EqualTo(count));
        }

        [Test]
        public void ArraysAreLimitedWithTotalCount()
        {
            var result = Run("return new int[205];");
            Assert.That(((JArray)result["returnValue"]["items"]).Count, Is.EqualTo(200));
            Assert.That((int)result["returnValue"]["totalCount"], Is.EqualTo(205));
        }
    }

    public static class CodeExecutorFeatureProbe
    {
        public static int Visited;
        private static int PrivateValue => 20;
        private static int PrivateMethod(int value) => value;
        [Obsolete("Use Replacement().", true)]
        public static int Removed() => 0;
    }
}

namespace UnityMCP.Editor.Tests
{
    public class CodeExecutorFeatureProbeBase
    {
        private int hidden = 5;
        public int Value => hidden;
    }

    public sealed class CodeExecutorFeatureProbeDerived : CodeExecutorFeatureProbeBase { }
}

namespace UnityMCP.Editor.Tests.A { public sealed class ExecuteCodeAmbiguousType { } }
namespace UnityMCP.Editor.Tests.B { public sealed class ExecuteCodeAmbiguousType { } }
