using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using IsuzuUnityCli.Cli;

namespace IsuzuUnityCli.Commands;

/// <summary>Reads the NUnit files Unity's own <c>-runTests</c> writes, and says what failed and why.</summary>
public static class TestResultsCommand
{
    /// <summary>With more failures than this each takes one line, so the list still fits what a shell tool shows.</summary>
    private const int MostInDetail = 10;

    private const int MostSkipReasons = 20;
    private const int MessageLength = 600;
    private const int LineLength = 200;
    private const int StackLines = 4;

    private sealed record Case(string Name, string Group, string Result, double Seconds, string Message, string Stack, string Output)
    {
        public bool Passed => Result == "Passed";

        /// <summary>An inconclusive test counts here as it does for verify: nothing says that it passed.</summary>
        public bool Failed => Result is "Failed" or "Inconclusive";

        public bool Skipped => !Passed && !Failed;
    }

    private sealed record ResultFile(string Path, IReadOnlyList<Case> Cases);

    /// <summary>A line of the --known file.</summary>
    private sealed record KnownFailure(string Pattern, Regex Matches, string Why);

    public static int Run(ParsedArgs parsed, CommandContext context)
    {
        if (parsed.Positional.Count == 0)
        {
            throw new CliException("test-results takes one or more files that Unity's -testResults wrote.", 2);
        }

        var filter = parsed.Option("filter") is { } pattern ? Pattern(pattern, "--filter") : null;
        var expected = parsed.Repeats.GetValueOrDefault("expect", []).Select(text => (Text: text, Matches: Pattern(text, "--expect"))).ToList();
        var known = parsed.Repeats.GetValueOrDefault("known", []).SelectMany(path => ReadKnown(context, path)).ToList();
        var everything = Files(context, parsed.Positional).Select(path => Read(context, path)).ToList();
        var files = everything.Select(file => Narrow(file, filter)).ToList();
        var cases = files.SelectMany(file => file.Cases).ToList();

        var excused = cases.Where(test => test.Failed && known.Any(line => line.Matches.IsMatch(test.Name))).ToList();
        var failures = cases.Where(test => test.Failed && !known.Any(line => line.Matches.IsMatch(test.Name))).ToList();
        var outdated = known.Where(line => cases.Where(test => line.Matches.IsMatch(test.Name)).ToList() is { Count: > 0 } matching
            && matching.Any(test => test.Passed) && !matching.Any(test => test.Failed)).ToList();

        var earlier = parsed.Repeats.TryGetValue("baseline", out var paths)
            ? Files(context, paths).SelectMany(path => Narrow(Read(context, path), filter).Cases).ToList()
            : null;
        var compared = earlier is null ? null
            : TestBaseline.Of(earlier.Where(test => test.Failed).Select(test => test.Name).ToList())
                .Compare(failures.Select(test => test.Name).ToList());
        var added = compared is null ? failures : compared.New.Select(position => failures[position]).ToList();
        var before = failures.Where((_, position) => compared?.New.Contains(position) == false).ToList();
        var passed = cases.Where(test => test.Passed).Select(test => test.Name).ToHashSet(StringComparer.Ordinal);
        var failed = cases.Where(test => test.Failed).Select(test => test.Name).ToHashSet(StringComparer.Ordinal);
        var gone = compared?.Gone.Where(name => !failed.Contains(name)).ToList() ?? [];
        var mended = gone.Where(passed.Contains).ToList();
        var notRun = gone.Where(name => !passed.Contains(name)).ToList();

        var passedBefore = Named(earlier, test => test.Passed);
        var secondsBefore = (earlier ?? []).GroupBy(test => test.Name, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Max(test => test.Seconds), StringComparer.Ordinal);
        var regressed = added.Where(test => passedBefore.Contains(test.Name)).ToList();
        var absent = added.Where(test => !secondsBefore.ContainsKey(test.Name)).ToList();
        var unproven = added.Except(regressed).Except(absent).ToList();

        // A skipped or inconclusive test proves nothing, so it does not meet the expectation either.
        var missing = expected.Where(wanted => !everything.SelectMany(file => file.Cases)
            .Any(test => (test.Passed || test.Result == "Failed") && wanted.Matches.IsMatch(test.Name))).Select(wanted => wanted.Text).ToList();

        if (parsed.HasFlag("raw"))
        {
            var printed = new JsonObject
            {
                ["files"] = new JsonArray(files.Select(file => (JsonNode)Counts(file)).ToArray()),
                ["tests"] = new JsonArray(cases.Where(test => filter is not null || !test.Passed)
                    .Select(test => (JsonNode)Describe(test)).ToArray()),
            };

            if (known.Count > 0)
            {
                printed["known"] = Names(excused.Select(test => test.Name));
                printed["knownButPassed"] = Names(outdated.Select(line => line.Pattern));
            }

            if (compared is not null)
            {
                printed["baseline"] = new JsonObject
                {
                    ["new"] = Names(added.Select(test => test.Name)),
                    ["passedBefore"] = Names(regressed.Select(test => test.Name)),
                    ["notInBaseline"] = Names(absent.Select(test => test.Name)),
                    ["known"] = Names(before.Select(test => test.Name)),
                    ["fixed"] = Names(mended),
                    ["notRun"] = Names(notRun),
                };
            }

            if (expected.Count > 0)
            {
                printed["expectedButNotRun"] = Names(missing);
            }

            JsonOutput.Print(context.Out, printed, context.Indented);
        }
        else
        {
            foreach (var file in files)
            {
                context.Out.WriteLine(Summary(file));
            }

            if (compared is null)
            {
                WriteFailures(context.Out, added, "");
            }
            else
            {
                context.Out.WriteLine($"against the baseline: {added.Count} new, {before.Count} known");
                WriteFailures(context.Out, regressed, "new, passed before: ", secondsBefore);
                WriteFailures(context.Out, unproven, "new, neither passed nor failed before: ", secondsBefore);
                WriteFailures(context.Out, absent, "new, not in the baseline: ");
                WriteLines(context.Out, "failed before too: ",
                    before.Select(test => test.Name + Took(test, secondsBefore) + (before.Count > MostInDetail ? "" : Reason(test.Message))));
                WriteLines(context.Out, "fixed: ", mended);
                WriteLines(context.Out, "failed before and did NOT run now: ", notRun);
            }

            foreach (var line in known)
            {
                var matching = excused.Count(test => line.Matches.IsMatch(test.Name));

                if (matching > 0)
                {
                    context.Out.WriteLine($"known, {matching} failed: {line.Pattern}{Reason(line.Why)}");
                }
            }

            WriteLines(context.Out, "listed as known, but passed now: ", outdated.Select(line => line.Pattern));

            if (filter is not null)
            {
                WriteLines(context.Out, "passed: ", cases.Where(test => test.Passed).Select(test => test.Name));
            }

            WriteSkipped(context.Out, cases.Where(test => test.Skipped));
        }

        WriteLines(context.Err, "expected, but did not run to a result: ", missing);

        // A file without tests is a run that did not test anything, which reads as success otherwise.
        var empty = everything.Where(file => file.Cases.Count == 0).ToList();
        WriteLines(context.Err, "No tests ran in ", empty.Select(file => file.Path));

        if (cases.Count == 0 && empty.Count < everything.Count)
        {
            context.Err.WriteLine("No test matches the filter.");
        }

        return added.Count > 0 || missing.Count > 0 || empty.Count > 0 || cases.Count == 0 ? 1 : 0;
    }

    private static HashSet<string> Named(IEnumerable<Case>? cases, Func<Case, bool> wanted) =>
        (cases ?? []).Where(wanted).Select(test => test.Name).ToHashSet(StringComparer.Ordinal);

    private static ResultFile Narrow(ResultFile file, Regex? filter) =>
        filter is null ? file : file with { Cases = file.Cases.Where(test => filter.IsMatch(test.Name)).ToList() };

    /// <summary>One regular expression a line, and why the tests it matches fail after a <c>#</c>.</summary>
    private static List<KnownFailure> ReadKnown(CommandContext context, string path)
    {
        string[] lines;

        try
        {
            lines = File.ReadAllLines(Existing(context, path));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new CliException($"--known '{path}' could not be read ({e.Message}).", 2);
        }

        var known = new List<KnownFailure>();

        foreach (var line in lines)
        {
            var parts = new Regex(@"(?:^|\s+)#\s*").Split(line.Trim(), 2);

            if (parts[0].Length > 0)
            {
                known.Add(new KnownFailure(parts[0], Pattern(parts[0], $"In '{path}', {parts[0]}"), parts.ElementAtOrDefault(1) ?? ""));
            }
        }

        return known;
    }

    private static Regex Pattern(string text, string source)
    {
        try
        {
            return new Regex(text, RegexOptions.CultureInvariant);
        }
        catch (ArgumentException e)
        {
            throw new CliException($"{source} is not a regular expression ({e.Message}).", 2);
        }
    }

    /// <summary>Expands <c>*</c> and <c>?</c> in file names, which PowerShell and cmd hand over as they are.</summary>
    private static IEnumerable<string> Files(CommandContext context, IEnumerable<string> paths)
    {
        var all = new List<string>();

        foreach (var path in paths)
        {
            var name = Path.GetFileName(path);

            if (name.AsSpan().IndexOfAny('*', '?') < 0)
            {
                all.Add(path);
                continue;
            }

            var folder = Path.GetDirectoryName(path) ?? "";
            string[] found;

            try
            {
                found = Directory.GetFiles(Path.Combine(context.WorkingDirectory, folder), name);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            {
                throw new CliException($"'{path}' could not be read ({e.Message}).", 2);
            }

            if (found.Length == 0)
            {
                throw new CliException($"No file matches '{path}'.", 2);
            }

            all.AddRange(found.Select(file => Path.Combine(folder, Path.GetFileName(file))).Order(StringComparer.Ordinal));
        }

        return all.Distinct(StringComparer.Ordinal);
    }

    /// <summary>The native build carries no text for the exceptions of the runtime, so a missing file is named here.</summary>
    private static string Existing(CommandContext context, string path)
    {
        var full = Path.Combine(context.WorkingDirectory, path);
        return File.Exists(full) ? full : throw new CliException($"'{path}' does not exist.", 2);
    }

    private static ResultFile Read(CommandContext context, string path)
    {
        XElement? root;

        try
        {
            root = XDocument.Load(Existing(context, path)).Root;
        }
        catch (XmlException e)
        {
            throw new CliException($"'{path}' is not complete XML ({e.Message}). Unity writes it when the tests have ended.", 2);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new CliException($"'{path}' could not be read ({e.Message}).", 2);
        }

        if (root?.Name.LocalName != "test-run")
        {
            throw new CliException($"'{path}' holds no test results. It takes what Unity's -testResults wrote.", 2);
        }

        var cases = root.Descendants("test-case").Select(test => Of(test, ""))
            // A one-time teardown fails after its tests were recorded, so no test carries the failure.
            .Concat(root.Descendants("test-suite").Where(suite => Text(suite, "site") == "TearDown" && Result(suite) == "Failed")
                .Select(suite => Of(suite, " (OneTimeTearDown)")))
            .ToList();

        return new ResultFile(path, cases);
    }

    private static Case Of(XElement element, string suffix)
    {
        var failure = element.Element("failure");
        var message = failure?.Element("message") ?? element.Element("reason")?.Element("message");
        double.TryParse(Text(element, "duration"), NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds);

        var name = (Text(element, "fullname") is { Length: > 0 } full ? full : Text(element, "name")) + suffix;
        var method = Text(element, "methodname");

        return new Case(
            name,
            method.Length > 0 ? $"{Text(element, "classname")}.{method}" : name,
            Result(element),
            seconds,
            message?.Value.Trim() ?? "",
            failure?.Element("stack-trace")?.Value.Trim() ?? "",
            element.Element("output")?.Value.Trim() ?? "");
    }

    /// <summary>The result without the site Unity can append, as in <c>Failed(Child)</c>.</summary>
    private static string Result(XElement element) => Text(element, "result").Split('(')[0];

    private static string Text(XElement element, string attribute) => element.Attribute(attribute)?.Value ?? "";

    private static string Summary(ResultFile file)
    {
        var inconclusive = Count(file, "Inconclusive");

        return $"{file.Path}: {file.Cases.Count} tests, {Count(file, "Passed")} passed, {Count(file, "Failed")} failed"
            + (inconclusive > 0 ? $", {inconclusive} inconclusive" : "")
            + $", {file.Cases.Count(test => test.Skipped)} skipped";
    }

    private static int Count(ResultFile file, string result) => file.Cases.Count(test => test.Result == result);

    /// <summary>Cases of one test method that failed with the same message are shown once.</summary>
    private static void WriteFailures(
        TextWriter output, IReadOnlyList<Case> failures, string label, IReadOnlyDictionary<string, double>? secondsBefore = null)
    {
        var groups = failures.GroupBy(test => (test.Group, test.Result, test.Message)).ToList();

        foreach (var group in groups)
        {
            var test = group.First();
            var more = group.Count() > 1 ? $" and {group.Count() - 1} more with other arguments" : "";
            var title = $"{label}{test.Result.ToLowerInvariant()}: {test.Name}{more}{Took(test, secondsBefore)}";

            if (groups.Count > MostInDetail)
            {
                output.WriteLine(title + Reason(test.Message));
                continue;
            }

            output.WriteLine(title);
            WriteIndented(output, Cut(test.Message, MessageLength));
            WriteIndented(output, string.Join('\n', test.Stack.ReplaceLineEndings("\n").Split('\n').Take(StackLines)));

            if (test.Output.Length > 0)
            {
                WriteIndented(output, "output: " + Cut(Unrepeated(test.Output), MessageLength));
            }
        }

        if (groups.Count > MostInDetail)
        {
            output.WriteLine("--filter <regex> shows a few of them with their stack traces");
        }
    }

    /// <summary>Tells a test that ran into its time limit from one that checked a wrong value.</summary>
    private static string Took(Case test, IReadOnlyDictionary<string, double>? secondsBefore) =>
        secondsBefore?.TryGetValue(test.Name, out var before) == true && Math.Max(before, test.Seconds) >= 1
            ? string.Create(CultureInfo.InvariantCulture, $" ({before:0.0} s before, {test.Seconds:0.0} s now)")
            : "";

    private static void WriteSkipped(TextWriter output, IEnumerable<Case> skipped)
    {
        var reasons = skipped.GroupBy(test => test.Message, StringComparer.Ordinal).OrderByDescending(group => group.Count()).ToList();

        foreach (var group in reasons.Take(MostSkipReasons))
        {
            var more = group.Count() > 1 ? $" and {group.Count() - 1} more" : "";
            output.WriteLine($"skipped: {group.First().Name}{more}{Reason(group.Key)}");
        }

        if (reasons.Count > MostSkipReasons)
        {
            output.WriteLine($"{reasons.Count - MostSkipReasons} more reasons to skip; --raw lists every test");
        }
    }

    private static void WriteIndented(TextWriter output, string text)
    {
        foreach (var line in text.ReplaceLineEndings("\n").Split('\n').Where(line => line.Trim().Length > 0))
        {
            output.WriteLine("  " + line.TrimEnd());
        }
    }

    /// <summary>A warning logged every frame takes one line, so what was logged after it still shows.</summary>
    private static string Unrepeated(string text)
    {
        var lines = new List<(string Text, int Count)>();

        foreach (var line in text.ReplaceLineEndings("\n").Split('\n').Select(line => line.TrimEnd()).Where(line => line.Length > 0))
        {
            if (lines.Count > 0 && lines[^1].Text == line)
            {
                lines[^1] = (line, lines[^1].Count + 1);
            }
            else
            {
                lines.Add((line, 1));
            }
        }

        return string.Join('\n', lines.Select(line => line.Count > 1 ? $"{line.Text} (x{line.Count})" : line.Text));
    }

    private static void WriteLines(TextWriter output, string label, IEnumerable<string> lines)
    {
        foreach (var line in lines)
        {
            output.WriteLine(label + line);
        }
    }

    private static string Reason(string message) =>
        message.Length == 0 ? "" : " | " + Cut(Regex.Replace(message, @"\s+", " "), LineLength);

    private static string Cut(string text, int length)
    {
        if (text.Length <= length)
        {
            return text;
        }

        var end = char.IsHighSurrogate(text[length - 1]) ? length - 1 : length;
        return text[..end] + "...";
    }

    private static JsonObject Counts(ResultFile file) => new()
    {
        ["path"] = file.Path,
        ["total"] = file.Cases.Count,
        ["passed"] = Count(file, "Passed"),
        ["failed"] = Count(file, "Failed"),
        ["inconclusive"] = Count(file, "Inconclusive"),
        ["skipped"] = file.Cases.Count(test => test.Skipped),
    };

    private static JsonObject Describe(Case test)
    {
        var described = new JsonObject
        {
            ["fullName"] = test.Name,
            ["result"] = test.Result,
            ["seconds"] = Math.Round(test.Seconds, 3),
        };

        foreach (var (name, value) in new[] { ("message", test.Message), ("stackTrace", test.Stack), ("output", test.Output) })
        {
            if (value.Length > 0)
            {
                described[name] = value;
            }
        }

        return described;
    }

    private static JsonArray Names(IEnumerable<string> names) =>
        new(names.Select(name => (JsonNode)JsonValue.Create(name)).ToArray());
}
