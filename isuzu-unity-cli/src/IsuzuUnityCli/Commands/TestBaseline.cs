using System.Text.Json;
using System.Text.Json.Nodes;
using IsuzuUnityCli.Cli;

namespace IsuzuUnityCli.Commands;

/// <summary>The tests that already failed in an earlier run, read from what <c>verify --test --raw</c> printed.</summary>
public sealed class TestBaseline
{
    private readonly IReadOnlyList<string> _failures;

    private TestBaseline(IReadOnlyList<string> failures)
    {
        _failures = failures;
    }

    /// <summary>How the failures of a later run divide against the baseline.</summary>
    /// <param name="New">Positions, in the later run's list, of the failures the baseline does not have.</param>
    /// <param name="Gone">Baseline failures absent from the later run's, whether they passed or did not run.</param>
    public sealed record Comparison(IReadOnlyList<int> New, IReadOnlyList<string> Gone);

    public static TestBaseline Of(IReadOnlyList<string> failures) => new(failures);

    public static TestBaseline Read(string path)
    {
        JsonObject? tests;

        try
        {
            tests = (JsonNode.Parse(File.ReadAllText(path)) as JsonObject)?["tests"] as JsonObject;
        }
        catch (JsonException e)
        {
            throw Refuse(path, $"is not JSON ({e.Message})");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw Refuse(path, $"could not be read ({e.Message})");
        }

        if (tests?["failures"] is not JsonArray failures)
        {
            throw Refuse(path, "holds no test results");
        }

        if (Text(tests["status"]) != "completed")
        {
            throw Refuse(path, "is from a run whose tests did not complete");
        }

        // The Editor caps how many failures it names. One left out here would later read as new.
        if (failures.Count < Number(tests["failed"]) + Number(tests["inconclusive"]))
        {
            throw Refuse(path, "names only some of the tests that failed");
        }

        var names = new List<string>(failures.Count);

        foreach (var failure in failures)
        {
            names.Add(Text((failure as JsonObject)?["fullName"])
                ?? throw Refuse(path, "has a failure without a fullName, which 4.5.0 and earlier did not print"));
        }

        return new TestBaseline(names);
    }

    /// <remarks>Counted rather than looked up: a parameterised test can put the same name in a run twice.</remarks>
    public Comparison Compare(IReadOnlyList<string> failures)
    {
        var remaining = _failures.GroupBy(name => name, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
        var added = new List<int>();

        for (var i = 0; i < failures.Count; i++)
        {
            if (remaining.TryGetValue(failures[i], out var left) && left > 0)
            {
                remaining[failures[i]] = left - 1;
            }
            else
            {
                added.Add(i);
            }
        }

        return new Comparison(added, remaining.Where(pair => pair.Value > 0).Select(pair => pair.Key).ToArray());
    }

    private static CliException Refuse(string path, string why) =>
        new($"--baseline {path} {why}. Save one with: isuzu-unity-cli verify --test --raw > before.json", 2);

    private static string? Text(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static int Number(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<int>(out var number) ? number : 0;
}
