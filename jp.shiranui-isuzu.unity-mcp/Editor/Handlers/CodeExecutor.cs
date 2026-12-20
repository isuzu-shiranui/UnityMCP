using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.Serialization;

using UnityEngine;

using UnityMCP.Editor.Core;

namespace UnityMCP.Editor.Handlers
{
    /// <summary>
    /// Compiles and runs a C# snippet inside the Editor.
    /// </summary>
    internal static class CodeExecutor
    {
        private static List<MetadataReference> cachedReferences;

        /// <summary>
        /// Assembly count when <see cref="cachedReferences"/> was built.
        /// </summary>
        /// <remarks>
        /// The list is rebuilt whenever the count moves. A list built once cannot see any
        /// assembly loaded after the first execution — including the ones this very method
        /// creates — and the snippet fails with "type exists but the compiler cannot see it".
        /// Rebuilding costs about a tenth of a second on a new snippet.
        /// </remarks>
        private static int cachedReferenceAssemblyCount = -1;

        /// <summary>
        /// Compiled snippets keyed by a hash of their source.
        /// </summary>
        /// <remarks>
        /// <c>Assembly.Load(byte[])</c> loads into the current domain and cannot be unloaded,
        /// so every distinct snippet costs one assembly for the rest of the session. Caching
        /// does not make loading unloadable, but it stops the common case — running the same
        /// code repeatedly — from growing the domain at all.
        /// </remarks>
        private static readonly Dictionary<string, MethodInfo> CompiledCache = new(StringComparer.Ordinal);

        /// <summary>Distinct snippets after which the accumulated assemblies are worth mentioning.</summary>
        private const int DistinctSnippetWarningThreshold = 100;

        /// <summary>First line of the <c>error</c> field when the snippet did not compile.</summary>
        internal const string CompileErrorPrefix = "Compilation failed:";

        private static bool warnedAboutAssemblyGrowth;

        private static readonly string[] DefaultUsings =
        {
            "System",
            "System.Collections",
            "System.Collections.Generic",
            "System.Linq",
            "System.Threading.Tasks",
            "UnityEngine",
            "UnityEditor",
            "UnityEngine.SceneManagement",
            "UnityEditor.SceneManagement",
            "UnityMCP.Editor",
            "Object = UnityEngine.Object"
        };

        /// <summary>Serializer for return values; matches the camelCase used everywhere else.</summary>
        private static readonly JsonSerializer ValueSerializer = JsonSerializer.Create(new JsonSerializerSettings
        {
            ContractResolver = new CamelCasePropertyNamesContractResolver(),
            ReferenceLoopHandling = ReferenceLoopHandling.Ignore,
            NullValueHandling = NullValueHandling.Ignore,
            Converters = { new UnityValueConverter() },
        });

        public static JObject Execute(JObject parameters)
        {
            string code;

            try
            {
                code = ReadCode(parameters);
            }
            catch (McpToolException e)
            {
                return new JObject { ["error"] = e.Message };
            }

            if (string.IsNullOrEmpty(code))
            {
                return new JObject { ["error"] = "Code parameter is required" };
            }

            try
            {
                var wrappedCode = Wrap(code);
                var hash = Hash(wrappedCode);

                if (!CompiledCache.TryGetValue(hash, out var method))
                {
                    var compiled = Compile(wrappedCode, code, out var errors);

                    if (compiled == null)
                    {
                        return new JObject { ["error"] = CompileErrorPrefix + "\n" + string.Join("\n", errors) };
                    }

                    method = compiled;
                    CompiledCache[hash] = method;
                    WarnIfDomainGrowing();
                }

                return Run(method, null);
            }
            catch (Exception e)
            {
                return new JObject { ["error"] = $"Error: {e.Message}" };
            }
        }

        /// <summary>
        /// Compiles a snippet into the cache without running it, answering with the compile error
        /// or null.
        /// </summary>
        /// <remarks>
        /// For a tool that runs a snippet frames after it was called: a compile error found then
        /// arrives as a failed job, after the frames before it have been spent.
        /// </remarks>
        internal static string Precompile(string code)
        {
            var wrappedCode = Wrap(code);
            var hash = Hash(wrappedCode);

            if (CompiledCache.ContainsKey(hash))
            {
                return null;
            }

            var compiled = Compile(wrappedCode, code, out var errors);

            if (compiled == null)
            {
                return CompileErrorPrefix + "\n" + string.Join("\n", errors);
            }

            CompiledCache[hash] = compiled;
            WarnIfDomainGrowing();
            return null;
        }

        /// <summary>
        /// Reads the snippet from either <c>code</c> or <c>code_base64</c>.
        /// </summary>
        /// <remarks>
        /// A snippet built by a real JSON encoder arrives intact through <c>code</c>. Base64 is
        /// for the case where the request is assembled by hand — a shell heredoc, string
        /// concatenation — and some layer reinterprets the backslashes in a C# string literal.
        /// The failure then surfaces as a compile error inside generated source the caller
        /// never sees ("Unrecognized escape sequence", "Newline in constant"), which is close
        /// to undiagnosable from the outside. Base64 has no escapes left to mangle.
        /// </remarks>
        private static string ReadCode(JObject parameters)
        {
            var encoded = parameters["code_base64"]?.ToString();

            if (!string.IsNullOrEmpty(encoded))
            {
                try
                {
                    return new UTF8Encoding(false).GetString(Convert.FromBase64String(encoded));
                }
                catch (FormatException e)
                {
                    throw new McpToolException("invalid_params", $"code_base64 is not valid base64: {e.Message}");
                }
            }

            return parameters["code"]?.ToString();
        }

        /// <summary>
        /// Compiles and runs a snippet that receives its arguments as <c>JObject args</c>.
        /// </summary>
        /// <remarks>
        /// The arguments are passed to the method rather than written into the source: a value
        /// interpolated into the code would change the hash, and every distinct argument set would
        /// then load one more assembly the domain can never unload.
        /// </remarks>
        public static JObject Execute(string code, JObject args)
        {
            if (string.IsNullOrEmpty(code))
            {
                return new JObject { ["error"] = "Code is empty" };
            }

            try
            {
                var wrappedCode = Wrap(code, withArgs: true);
                var hash = Hash(wrappedCode);

                if (!CompiledCache.TryGetValue(hash, out var method))
                {
                    var compiled = Compile(wrappedCode, code, out var errors);

                    if (compiled == null)
                    {
                        return new JObject { ["error"] = CompileErrorPrefix + "\n" + string.Join("\n", errors) };
                    }

                    method = compiled;
                    CompiledCache[hash] = method;
                    WarnIfDomainGrowing();
                }

                return Run(method, new object[] { args ?? new JObject() });
            }
            catch (Exception e)
            {
                return new JObject { ["error"] = $"Error: {e.Message}" };
            }
        }

        internal static string Wrap(string code) => Wrap(code, withArgs: false);

        /// <summary>
        /// The compilation unit around a snippet. With <paramref name="withArgs"/> the generated
        /// method is <c>Execute(Newtonsoft.Json.Linq.JObject args)</c> and the Linq namespace is
        /// imported so <c>args["x"].Value&lt;T&gt;()</c> resolves.
        /// </summary>
        /// <remarks>
        /// This output is hashed as the session's compiled-snippet cache key. Keep it deterministic:
        /// changing the wrapper between calls loads another assembly that the domain cannot unload.
        /// </remarks>
        internal static string Wrap(string code, bool withArgs)
        {
            var namespaces = withArgs ? DefaultUsings.Concat(new[] { "Newtonsoft.Json.Linq" }) : DefaultUsings;
            var usings = string.Join("\n", namespaces.Select(u => $"using {u};"));
            var signature = withArgs ? "Execute(Newtonsoft.Json.Linq.JObject args)" : "Execute()";

            return $@"
{usings}

namespace McpCodeExecution
{{
    public static class Runner
    {{
        public static object {signature}
        {{
#line 1 ""snippet""
{code}
#line default
            return null;
        }}
    }}
}}";
        }

        private static MethodInfo Compile(string wrappedCode, string snippet, out string[] errors)
        {
            EnsureReferences();

            var syntaxTree = CSharpSyntaxTree.ParseText(
                wrappedCode,
                new CSharpParseOptions(LanguageVersion.Latest));

            var compilation = CSharpCompilation.Create(
                "McpDynamic_" + Guid.NewGuid().ToString("N"),
                new[] { syntaxTree },
                cachedReferences,
                new CSharpCompilationOptions(
                    OutputKind.DynamicallyLinkedLibrary,
                    optimizationLevel: OptimizationLevel.Release,
                    allowUnsafe: true));

            using var stream = new MemoryStream();
            var emitResult = compilation.Emit(stream);

            if (!emitResult.Success)
            {
                errors = emitResult.Diagnostics
                    .Where(d => d.Severity == DiagnosticSeverity.Error)
                    .Select(d =>
                    {
                        const string marker = "#line 1 \"snippet\"\n";
                        var start = wrappedCode.IndexOf(marker, StringComparison.Ordinal) + marker.Length;
                        var offset = Math.Max(0, Math.Min(snippet.Length, d.Location.SourceSpan.Start - start));
                        var position = Microsoft.CodeAnalysis.Text.SourceText.From(snippet).Lines.GetLinePosition(offset);
                        return $"line {position.Line + 1}, column {position.Character + 1}: {d.GetMessage()}";
                    })
                    .ToArray();

                return null;
            }

            errors = Array.Empty<string>();

            var assembly = Assembly.Load(stream.ToArray());
            return assembly.GetType("McpCodeExecution.Runner")?.GetMethod("Execute");
        }

        /// <summary>
        /// Rebuilds the metadata reference list when the set of loaded assemblies has changed.
        /// </summary>
        private static void EnsureReferences()
        {
            var assemblies = AppDomain.CurrentDomain.GetAssemblies();

            if (cachedReferences != null && assemblies.Length == cachedReferenceAssemblyCount)
            {
                return;
            }

            var references = new List<MetadataReference>(assemblies.Length);

            foreach (var assembly in assemblies)
            {
                if (assembly.IsDynamic || string.IsNullOrEmpty(assembly.Location))
                {
                    continue;
                }

                try
                {
                    if (File.Exists(assembly.Location))
                    {
                        references.Add(MetadataReference.CreateFromFile(assembly.Location));
                    }
                }
                catch
                {
                    // An assembly whose file cannot be read simply is not referenceable.
                }
            }

            cachedReferences = references;
            cachedReferenceAssemblyCount = assemblies.Length;
        }

        private static JObject Run(MethodInfo method, object[] parameters)
        {
            var capturedOutput = new StringBuilder();
            var executingThreadId = Thread.CurrentThread.ManagedThreadId;

            // Only lines logged by this thread are captured. The event fires for every source
            // in the Editor, so without the check a snippet's output would be interleaved with
            // whatever background work happened to log at the same moment.
            void LogHandler(string message, string stackTrace, LogType logType)
            {
                if (Thread.CurrentThread.ManagedThreadId == executingThreadId)
                {
                    capturedOutput.AppendLine($"[{logType}] {message}");
                }
            }

            Application.logMessageReceived += LogHandler;

            object returnValue;
            try
            {
                returnValue = method.Invoke(null, parameters);
            }
            catch (TargetInvocationException tie)
            {
                var inner = Unwrap(tie);
                return new JObject { ["error"] = $"Runtime error: {inner.Message}" };
            }
            finally
            {
                Application.logMessageReceived -= LogHandler;
            }

            var result = new JObject
            {
                ["output"] = capturedOutput.ToString().TrimEnd(),
            };

            var (token, note) = DescribeReturnValue(returnValue);

            if (token != null)
            {
                result["returnValue"] = token;
            }

            if (note != null)
            {
                result["note"] = note;
            }

            return result;
        }

        /// <summary>
        /// Serializes the snippet's return value.
        /// </summary>
        /// <remarks>
        /// Serialized structurally rather than through <c>ToString()</c>, so a returned
        /// collection arrives as an actual array. <c>ToString()</c> on a list yields
        /// "System.Collections.Generic.List`1[UnityEngine.GameObject]", which tells the caller
        /// the type and nothing else.
        /// </remarks>
        /// <summary>The exception that actually happened, past every layer of reflection.</summary>
        /// <remarks>
        /// Unwrapping once is not enough: a snippet reaches Unity's internals by reflection too,
        /// so the reply read "Exception has been thrown by the target of an invocation" — the
        /// wrapper's own message, which says nothing about what went wrong. The cause behind one
        /// of those was a settings file that would not parse, and the inner exception named it.
        /// </remarks>
        private static Exception Unwrap(Exception e)
        {
            while (e is TargetInvocationException wrapper && wrapper.InnerException != null)
            {
                e = wrapper.InnerException;
            }

            return e;
        }

        private static (JToken Token, string Note) DescribeReturnValue(object returnValue)
        {
            switch (returnValue)
            {
                case null:
                    return (null, null);

                case Task task:
                    // Waiting here would block the Editor main thread on a continuation that
                    // may itself need that thread, which deadlocks the Editor outright.
                    if (!task.IsCompleted)
                    {
                        return (null,
                            "The snippet returned a Task that had not completed. Awaiting it would block the " +
                            "Editor main thread, so its value was not read. Drive the work to completion inside " +
                            "the snippet, or poll for the result from a later call.");
                    }

                    if (task.IsFaulted)
                    {
                        var inner = task.Exception?.GetBaseException();
                        return (null, $"The returned Task faulted: {inner?.Message}");
                    }

                    var taskType = task.GetType();
                    if (taskType.IsGenericType)
                    {
                        var value = taskType.GetProperty("Result")?.GetValue(task);
                        return (Serialize(value), null);
                    }

                    return (null, "The snippet returned a completed Task with no value.");

                default:
                    return (Serialize(returnValue), null);
            }
        }

        private static JToken Serialize(object value)
        {
            if (value == null)
            {
                return JValue.CreateNull();
            }

            if (value is JToken token)
            {
                return token;
            }

            if (value is UnityEngine.Object unityObject)
            {
                // A live UnityEngine.Object serializes into an enormous, mostly useless graph.
                return new JObject
                {
                    ["name"] = unityObject.name,
                    ["type"] = unityObject.GetType().Name,
                };
            }

            try
            {
                using var writer = new DepthLimitedTokenWriter();
                ValueSerializer.Serialize(writer, value);
                return writer.Token;
            }
            catch (Exception e)
            {
                // Falling back to ToString is still better than failing the whole call.
                return new JValue($"{value} (not serializable: {e.Message})");
            }
        }

        /// <summary>Unity values and objects inside a return value, written as their data.</summary>
        /// <remarks>
        /// Json.NET writes every public property. Unity's value types reach themselves through
        /// properties (Color.linear, Vector3.normalized), so writing one recursed until the stack
        /// overflowed, and a stack overflow ends the Editor process instead of reaching a catch. A
        /// live UnityEngine.Object would expand into its whole object graph.
        /// </remarks>
        private sealed class UnityValueConverter : JsonConverter
        {
            public override bool CanRead => false;

            public override bool CanConvert(Type objectType) =>
                typeof(UnityEngine.Object).IsAssignableFrom(objectType)
                || objectType == typeof(Vector2) || objectType == typeof(Vector3) || objectType == typeof(Vector4)
                || objectType == typeof(Vector2Int) || objectType == typeof(Vector3Int) || objectType == typeof(Quaternion)
                || objectType == typeof(Color) || objectType == typeof(Color32) || objectType == typeof(Rect)
                || objectType == typeof(Bounds) || objectType == typeof(Matrix4x4);

            public override object ReadJson(JsonReader reader, Type objectType, object existingValue, JsonSerializer serializer) =>
                throw new NotSupportedException();

            public override void WriteJson(JsonWriter writer, object value, JsonSerializer serializer) =>
                Describe(value).WriteTo(writer);

            private static JToken Describe(object value)
            {
                switch (value)
                {
                    case UnityEngine.Object unityObject:
                        return unityObject == null
                            ? JValue.CreateNull()
                            : new JObject { ["name"] = unityObject.name, ["type"] = unityObject.GetType().Name };
                    case Vector2 v:
                        return new JObject { ["x"] = v.x, ["y"] = v.y };
                    case Vector3 v:
                        return new JObject { ["x"] = v.x, ["y"] = v.y, ["z"] = v.z };
                    case Vector4 v:
                        return new JObject { ["x"] = v.x, ["y"] = v.y, ["z"] = v.z, ["w"] = v.w };
                    case Vector2Int v:
                        return new JObject { ["x"] = v.x, ["y"] = v.y };
                    case Vector3Int v:
                        return new JObject { ["x"] = v.x, ["y"] = v.y, ["z"] = v.z };
                    case Quaternion q:
                        return new JObject { ["x"] = q.x, ["y"] = q.y, ["z"] = q.z, ["w"] = q.w };
                    case Color c:
                        return new JObject { ["r"] = c.r, ["g"] = c.g, ["b"] = c.b, ["a"] = c.a };
                    case Color32 c:
                        return new JObject { ["r"] = (int)c.r, ["g"] = (int)c.g, ["b"] = (int)c.b, ["a"] = (int)c.a };
                    case Rect r:
                        return new JObject { ["x"] = r.x, ["y"] = r.y, ["width"] = r.width, ["height"] = r.height };
                    case Bounds b:
                        return new JObject { ["center"] = Describe(b.center), ["size"] = Describe(b.size) };
                    case Matrix4x4 m:
                        return new JArray(Enumerable.Range(0, 4).Select(row => new JArray(m[row, 0], m[row, 1], m[row, 2], m[row, 3])));
                    default:
                        return new JValue(value.ToString());
                }
            }
        }

        /// <summary>A token writer that refuses a value nested deeper than any reply needs.</summary>
        /// <remarks>
        /// Json.NET's MaxDepth applies to reading only, and its loop check stops only a value equal to one
        /// already being written. A property that returns a different value at every level recurses
        /// until the stack overflows.
        /// </remarks>
        private sealed class DepthLimitedTokenWriter : JTokenWriter
        {
            private const int MaxNesting = 32;
            private int nesting;

            public override void WriteStartObject()
            {
                Enter();
                base.WriteStartObject();
            }

            public override void WriteStartArray()
            {
                Enter();
                base.WriteStartArray();
            }

            protected override void WriteEnd(JsonToken token)
            {
                nesting--;
                base.WriteEnd(token);
            }

            private void Enter()
            {
                if (++nesting > MaxNesting)
                {
                    throw new JsonSerializationException($"nested more than {MaxNesting} levels deep");
                }
            }
        }

        private static void WarnIfDomainGrowing()
        {
            if (warnedAboutAssemblyGrowth || CompiledCache.Count < DistinctSnippetWarningThreshold)
            {
                return;
            }

            warnedAboutAssemblyGrowth = true;
            Debug.LogWarning(
                $"[CodeExecutor] {CompiledCache.Count} distinct snippets have been compiled this session. " +
                "Each loads an assembly that .NET cannot unload; a domain reload (recompile or entering " +
                "play mode) reclaims them.");
        }

        private static string Hash(string text)
        {
            using var sha = SHA256.Create();
            var bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(text));

            var builder = new StringBuilder(bytes.Length * 2);
            foreach (var b in bytes)
            {
                builder.Append(b.ToString("x2"));
            }

            return builder.ToString();
        }
    }
}
