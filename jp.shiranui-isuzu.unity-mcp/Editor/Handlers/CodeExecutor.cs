using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.Serialization;

using UnityEditor;
using UnityEngine;

using UnityMCP.Editor.Core;

namespace UnityMCP.Editor.Handlers
{
    /// <summary>
    /// Compiles and runs a C# snippet inside the Editor.
    /// </summary>
    [InitializeOnLoad]
    internal static class CodeExecutor
    {
        /// <summary>
        /// One reference per assembly file, kept for the session.
        /// </summary>
        /// <remarks>
        /// Building a <see cref="MetadataReference"/> is what makes a first compile slow: a fresh
        /// set costs about 400 ms, while a compile against references Roslyn has already read
        /// takes about 15 ms.
        /// </remarks>
        private static readonly Dictionary<string, MetadataReference> ReferencesByLocation = new(StringComparer.Ordinal);

        private static List<MetadataReference> cachedReferences;

        /// <summary>
        /// Files of the loaded assemblies when <see cref="cachedReferences"/> was built.
        /// </summary>
        /// <remarks>
        /// Compared as a set of files rather than a count of assemblies. Every snippet loads an
        /// assembly with no file, so a count moves on each new snippet and threw the references
        /// away each time. A list that never changes would miss assemblies loaded later.
        /// </remarks>
        private static HashSet<string> cachedReferenceLocations;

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
            "System.IO",
            "System.Linq",
            "System.Reflection",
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

        /// <summary>Drops empty fields from the reply envelope; the return value is left as the snippet gave it.</summary>
        private static JObject Trim(JObject result)
        {
            foreach (var property in result.Properties().ToArray())
                if (property.Name != "returnValue" && (property.Value.Type == JTokenType.Null
                    || property.Value.Type == JTokenType.String && property.Value.Value<string>().Length == 0
                    || property.Value is JContainer container && !container.HasValues))
                    property.Remove();
            return result;
        }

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
        /// <summary>The snippet from <c>code</c> or <c>code_base64</c>, for the args overload.</summary>
        internal static string ReadSnippet(JObject parameters) => ReadCode(parameters);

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
            var returnType = HasTopLevelAwait(code) ? "async Task<object>" : "object";

            return $@"
{usings}

namespace McpCodeExecution
{{
    public static class Runner
    {{
        public static {returnType} {signature}
        {{
#line 1 ""snippet""
{code}
#line default
            return null;
        }}
    }}
}}";
        }

        internal static bool HasTopLevelAwait(string code)
        {
            // Parsing runs on every call, cached snippets included, so most snippets skip it.
            if (code.IndexOf("await", StringComparison.Ordinal) < 0)
            {
                return false;
            }

            var tree = CSharpSyntaxTree.ParseText(
                "class Snippet { async Task<object> Execute() {\n" + code + "\n} }",
                new CSharpParseOptions(LanguageVersion.Latest));
            var body = tree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>().First().Body;
            return body.DescendantNodes(node =>
                    !(node is AnonymousFunctionExpressionSyntax) && !(node is LocalFunctionStatementSyntax))
                .Any(node => node is AwaitExpressionSyntax
                    || node is ForEachStatementSyntax loop && loop.AwaitKeyword.IsKind(SyntaxKind.AwaitKeyword)
                    || node is ForEachVariableStatementSyntax variables && variables.AwaitKeyword.IsKind(SyntaxKind.AwaitKeyword)
                    || node is UsingStatementSyntax resource && resource.AwaitKeyword.IsKind(SyntaxKind.AwaitKeyword)
                    || node is LocalDeclarationStatementSyntax declaration && declaration.AwaitKeyword.IsKind(SyntaxKind.AwaitKeyword));
        }

        private static MethodInfo Compile(string wrappedCode, string snippet, out string[] errors)
        {
            EnsureReferences();

            var syntaxTree = CSharpSyntaxTree.ParseText(
                wrappedCode,
                new CSharpParseOptions(LanguageVersion.Latest));

            var compilation = CreateCompilation(syntaxTree);
            var image = Emit(compilation, out var diagnostics);

            if (image == null)
            {
                // Only once the public surface has failed: with every member visible, a name that
                // resolves against it can become ambiguous.
                var open = CreateCompilation(syntaxTree, nonPublic: true);
                image = Emit(open, out var remaining);

                if (remaining.Length < diagnostics.Length)
                {
                    compilation = open;
                    diagnostics = remaining;
                }
            }

            if (image == null)
            {
                var shown = new List<string>();
                var lines = new HashSet<int>();
                foreach (var diagnostic in diagnostics)
                {
                    const string marker = "#line 1 \"snippet\"";
                    var start = wrappedCode.IndexOf('\n', wrappedCode.IndexOf(marker, StringComparison.Ordinal)) + 1;
                    var offset = Math.Max(0, Math.Min(snippet.Length, diagnostic.Location.SourceSpan.Start - start));
                    var position = Microsoft.CodeAnalysis.Text.SourceText.From(snippet).Lines.GetLinePosition(offset);
                    if (shown.Count == 3 || !lines.Add(position.Line)) continue;
                    string hint = null;
                    try { hint = Hint(compilation, syntaxTree, diagnostic); }
                    catch { /* Diagnostics must remain usable when semantic information is incomplete. */ }
                    shown.Add($"line {position.Line + 1}, column {position.Character + 1}: {diagnostic.GetMessage()}" +
                        (hint == null ? "" : " Hint: " + hint));
                }
                if (diagnostics.Length > shown.Count) shown.Add($"{diagnostics.Length - shown.Count} more errors.");
                errors = shown.ToArray();

                return null;
            }

            errors = Array.Empty<string>();

            var assembly = Assembly.Load(image);
            return assembly.GetType("McpCodeExecution.Runner")?.GetMethod("Execute");
        }

        private static byte[] Emit(CSharpCompilation compilation, out Diagnostic[] errors)
        {
            using var stream = new MemoryStream();
            var result = compilation.Emit(stream);
            errors = result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();

            return result.Success ? stream.ToArray() : null;
        }

        /// <summary>
        /// Brings the reference list up to date with the assembly files now loaded.
        /// </summary>
        private static void EnsureReferences()
        {
            var locations = new HashSet<string>(StringComparer.Ordinal);
            var names = new HashSet<string>(StringComparer.Ordinal);

            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (assembly.IsDynamic)
                {
                    continue;
                }

                var location = assembly.Location;
                if (!string.IsNullOrEmpty(location))
                {
                    locations.Add(location);
                    names.Add(assembly.GetName().Name);
                }
            }

            if (cachedReferenceLocations != null && cachedReferenceLocations.SetEquals(locations))
            {
                return;
            }

            var references = new List<MetadataReference>(locations.Count);

            foreach (var location in locations)
            {
                if (ReferencesByLocation.TryGetValue(location, out var reference))
                {
                    references.Add(reference);
                    continue;
                }

                try
                {
                    if (File.Exists(location))
                    {
                        reference = MetadataReference.CreateFromFile(location);
                        ReferencesByLocation.Add(location, reference);
                        references.Add(reference);
                    }
                }
                catch
                {
                    // An assembly whose file cannot be read simply is not referenceable.
                }
            }

            cachedReferences = references;
            cachedReferenceLocations = locations;
            cachedReferenceNames = names;
            cachedAccessChecks = null;
        }

        internal static object TaskValue(Task task)
        {
            for (var type = task.GetType(); type != null; type = type.BaseType)
                if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Task<>))
                    return type.GetGenericArguments()[0].FullName == "System.Threading.Tasks.VoidTaskResult"
                        ? null : type.GetProperty("Result").GetValue(task);
            return null;
        }

        /// <param name="nonPublic">Lets the snippet name private and internal members of any assembly.</param>
        /// <remarks>
        /// The runtime checks access as well. Mono skips that for an assembly compiled with
        /// <c>allowUnsafe</c>, and CoreCLR for the assemblies named by <c>IgnoresAccessChecksTo</c>.
        /// </remarks>
        private static CSharpCompilation CreateCompilation(SyntaxTree tree, bool nonPublic = false)
        {
            var options = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary,
                optimizationLevel: OptimizationLevel.Release, allowUnsafe: true);
            var trees = new List<SyntaxTree> { tree };

            if (nonPublic && IgnoreAccessibility != null)
            {
                options = options.WithMetadataImportOptions(MetadataImportOptions.All);
                IgnoreAccessibility.SetValue(options, Enum.ToObject(IgnoreAccessibility.PropertyType, IgnoreAccessibilityFlag));
                trees.Add(cachedAccessChecks ??=
                    CSharpSyntaxTree.ParseText(AccessChecksSource(), new CSharpParseOptions(LanguageVersion.Latest)));
            }

            return CSharpCompilation.Create("McpDynamic_" + Guid.NewGuid().ToString("N"), trees, cachedReferences, options);
        }

        /// <summary>Roslyn has the switch and does not publish it.</summary>
        private static readonly PropertyInfo IgnoreAccessibility = typeof(CSharpCompilationOptions)
            .GetProperty("TopLevelBinderFlags", BindingFlags.Instance | BindingFlags.NonPublic);

        /// <summary><c>BinderFlags.IgnoreAccessibility</c>.</summary>
        private const uint IgnoreAccessibilityFlag = 1u << 22;

        /// <summary>Simple names of the referenced assemblies, which need not match their file names.</summary>
        private static HashSet<string> cachedReferenceNames;

        private static SyntaxTree cachedAccessChecks;

        private static string AccessChecksSource()
        {
            var names = cachedReferenceNames.Select(name =>
                $"[assembly: System.Runtime.CompilerServices.IgnoresAccessChecksTo({SymbolDisplay.FormatLiteral(name, true)})]");

            return string.Join("\n", names) + @"
namespace System.Runtime.CompilerServices
{
    [AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
    internal sealed class IgnoresAccessChecksToAttribute : Attribute
    {
        public IgnoresAccessChecksToAttribute(string assemblyName) { }
    }
}";
        }

        private static string Hint(CSharpCompilation compilation, SyntaxTree tree, Diagnostic diagnostic)
        {
            var node = tree.GetRoot().FindNode(diagnostic.Location.SourceSpan, getInnermostNodeForTie: true);
            var model = compilation.GetSemanticModel(tree);
            if (diagnostic.Id == "CS1061" || diagnostic.Id == "CS0117")
            {
                var member = node.AncestorsAndSelf().OfType<MemberAccessExpressionSyntax>().FirstOrDefault();
                if (member == null) return null;
                var type = model.GetSymbolInfo(member.Expression).Symbol as INamedTypeSymbol
                    ?? model.GetTypeInfo(member.Expression).Type;
                if (type == null || type.TypeKind == TypeKind.Error) return null;
                var name = member.Name.Identifier.ValueText;
                var staticReceiver = model.GetSymbolInfo(member.Expression).Symbol is INamedTypeSymbol;
                var candidates = new List<ISymbol>();
                for (var current = type as INamedTypeSymbol; current != null; current = current.BaseType)
                    candidates.AddRange(current.GetMembers().Where(symbol => !symbol.IsImplicitlyDeclared
                        && symbol.IsStatic == staticReceiver
                        && (symbol is IMethodSymbol || symbol is IPropertySymbol || symbol is IFieldSymbol || symbol is IEventSymbol)
                        && model.IsAccessible(member.SpanStart, symbol) && Distance(name, symbol.Name) <= Math.Min(2, name.Length / 3)));
                var signatures = candidates.OrderBy(symbol => Distance(name, symbol.Name))
                    .ThenBy(symbol => symbol.ToDisplayString(), StringComparer.Ordinal)
                    .Select(symbol => symbol.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat.WithMemberOptions(
                        SymbolDisplayMemberOptions.IncludeType | SymbolDisplayMemberOptions.IncludeContainingType | SymbolDisplayMemberOptions.IncludeParameters))).Distinct().Take(3).ToArray();
                return signatures.Length > 0 ? string.Join("; ", signatures) : null;
            }
            if (diagnostic.Id == "CS0246" || diagnostic.Id == "CS0103")
            {
                if (diagnostic.Id == "CS0103" && !(node.Parent is MemberAccessExpressionSyntax access && access.Expression == node))
                    return null;
                var name = node is GenericNameSyntax generic ? generic.Identifier.ValueText : node.ToString();
                var arity = node is GenericNameSyntax genericName ? genericName.Arity : 0;
                var matches = compilation.GetSymbolsWithName(name, SymbolFilter.Type).OfType<INamedTypeSymbol>().ToArray();
                // Referenced namespaces are not included by GetSymbolsWithName.
                foreach (var reference in compilation.References)
                    if (compilation.GetAssemblyOrModuleSymbol(reference) is IAssemblySymbol assembly)
                        matches = matches.Concat(FindTypes(assembly.GlobalNamespace, name)).ToArray();
                var unique = matches.Where(symbol => symbol.Arity == arity && model.IsAccessible(node.SpanStart, symbol)).Distinct(SymbolEqualityComparer.Default).ToArray();
                return unique.Length == 1 ? unique[0].ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) : null;
            }
            if (diagnostic.Id == "CS0619" || diagnostic.Id == "CS0618")
            {
                var symbol = model.GetSymbolInfo(node).Symbol;
                var attribute = symbol?.GetAttributes().FirstOrDefault(value => value.AttributeClass?.ToDisplayString() == "System.ObsoleteAttribute");
                return attribute != null && attribute.ConstructorArguments.Length > 0 ? attribute.ConstructorArguments[0].Value as string : null;
            }
            return null;
        }

        private static IEnumerable<INamedTypeSymbol> FindTypes(INamespaceOrTypeSymbol scope, string name)
        {
            foreach (var member in scope.GetMembers())
            {
                if (member is INamedTypeSymbol type && type.Name == name) yield return type;
                if (member is INamespaceOrTypeSymbol child)
                    foreach (var match in FindTypes(child, name)) yield return match;
            }
        }

        private static int Distance(string left, string right)
        {
            var row = Enumerable.Range(0, right.Length + 1).ToArray();
            for (var i = 1; i <= left.Length; i++)
            {
                var diagonal = row[0]; row[0] = i;
                for (var j = 1; j <= right.Length; j++)
                {
                    var previous = row[j];
                    row[j] = Math.Min(Math.Min(row[j] + 1, row[j - 1] + 1), diagonal + (left[i - 1] == right[j - 1] ? 0 : 1));
                    diagonal = previous;
                }
            }
            return row[right.Length];
        }

        private static JObject Run(MethodInfo method, object[] parameters)
        {
            var execution = new SnippetExecution();
            var previous = SnippetExecution.Current;
            var previousContext = System.Threading.SynchronizationContext.Current;
            SnippetExecution.Current = execution;
            System.Threading.SynchronizationContext.SetSynchronizationContext(SnippetContext.Instance);
            var deferred = false;
            try
            {
                var returnValue = method.Invoke(null, parameters);
                if (returnValue is Task task)
                {
                    var flattened = Flatten(task, method.ReturnType == typeof(Task<object>));
                    if (!flattened.IsCompleted)
                    {
                        execution.Observe(flattened, value => Result(value, execution));
                        deferred = true;
                        return new DeferredToolResult(execution.Item);
                    }

                    returnValue = flattened.GetAwaiter().GetResult();
                }

                return Result(returnValue, execution);
            }
            catch (Exception error)
            {
                return RuntimeError(Unwrap(error), execution.Output);
            }
            finally
            {
                SnippetExecution.Current = previous;
                System.Threading.SynchronizationContext.SetSynchronizationContext(previousContext);
                if (!deferred)
                {
                    execution.Dispose();
                }
            }
        }

        /// <summary>
        /// Waits through Tasks the snippet returned. A fault in the wrapper is the snippet's own exception;
        /// a returned Task that faults or is cancelled is handed back unread so the result can describe it.
        /// </summary>
        private static async Task<object> Flatten(Task task, bool wrapper)
        {
            var value = wrapper ? await (Task<object>)task : task;
            while (value is Task inner)
            {
                try
                {
                    await inner;
                }
                catch
                {
                    return inner;
                }

                value = TaskValue(inner);
            }

            return value;
        }

        internal static JObject RuntimeError(Exception error, string output) => Trim(new JObject
        {
            ["error"] = $"Runtime error: {Unwrap(error).Message}",
            ["output"] = output,
        });

        private static JObject Result(object returnValue, SnippetExecution execution)
        {
            var result = new JObject
            {
                ["output"] = execution.Output,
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

            var unsaved = execution.ScenesUnsavedAfterSave();
            if (unsaved.Length > 0)
            {
                result["unsavedScenes"] = new JArray(unsaved);
            }

            return Trim(result);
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
                    if (task.IsCanceled) return (null, "The returned Task was cancelled.");
                    if (task.IsFaulted)
                    {
                        var inner = task.Exception.GetBaseException();
                        return (null, $"The returned Task faulted: {inner.GetType().FullName}: {inner.Message}");
                    }
                    return DescribeReturnValue(TaskValue(task));

                default:
                    return (Serialize(returnValue), null);
            }
        }

        private static JToken Serialize(object value)
        {
            try
            {
                return SerializeValue(value, 0);
            }
            catch (Exception error)
            {
                return new JValue($"{value} (not serializable: {error.Message})");
            }
        }

        private static JToken SerializeValue(object value, int depth)
        {
            if (depth > 32) throw new JsonSerializationException("nested more than 32 levels deep");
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
                if (unityObject == null) return JValue.CreateNull();
                // A live UnityEngine.Object serializes into an enormous, mostly useless graph.
                return new JObject
                {
                    ["name"] = unityObject.name,
                    ["type"] = unityObject.GetType().Name,
                };
            }

            if (value is System.Collections.IEnumerable sequence && !(value is string) && !(value is System.Collections.IDictionary))
            {
                var items = new JArray();
                long count = 0;
                foreach (var item in sequence)
                {
                    if (count < 200) items.Add(SerializeValue(item, depth + 1));
                    count++;
                }
                return count > 200
                    ? new JObject { ["items"] = items, ["totalCount"] = count, ["truncated"] = true }
                    : (JToken)items;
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
