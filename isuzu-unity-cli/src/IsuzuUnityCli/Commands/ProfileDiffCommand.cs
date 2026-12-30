using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using IsuzuUnityCli.Cli;

namespace IsuzuUnityCli.Commands;

/// <summary>Compares two measurements lap by lap, so a change can be told from the noise.</summary>
/// <remarks>
/// It reads what <c>McpSnippet.Measure</c> saves, and also a plain <c>{"name": [ms, ms, ms]}</c>,
/// so that times taken by a script of the project's own can be compared too. Several files of one
/// side are taken as one measurement with all their laps: starting Unity again changes times by more
/// than the laps of one start are apart.
/// </remarks>
public static class ProfileDiffCommand
{
    private const int DefaultTop = 20;

    /// <summary>How much slower a fixed calculation has to be before the computer counts as slower.</summary>
    private const double SlowerHost = 0.1;

    /// <summary>How many more cores other programs have to use before it is worth a note.</summary>
    private const double BusierHost = 1;

    /// <summary>The part of the GPU memory that has to be in use before it counts as full. Frames take no longer until nearly all of it is.</summary>
    private const double FullGpuMemory = 0.99;

    private const int ShownPackages = 5;

    /// <summary>The costs of one name, one value per lap.</summary>
    private sealed record Series(double[] Milliseconds, double[]? Calls)
    {
        public double Middle => Median(Milliseconds);

        /// <summary>How far apart the laps are, or null when a single lap cannot tell.</summary>
        public double? Spread => Milliseconds.Length > 1 ? Milliseconds.Max() - Milliseconds.Min() : null;
    }

    private sealed record Measurement(JsonObject Root, Dictionary<string, Series> Markers)
    {
        public int Laps => Markers.Values.Max(series => series.Milliseconds.Length);
    }

    /// <summary>The files of one side, and their laps put together.</summary>
    private sealed record Side(List<Measurement> Files, Dictionary<string, Series> Markers)
    {
        public double[]? Times(string group, string name)
        {
            var laps = Files.Select(file => Numbers(file.Root[group]?[name])).ToList();
            return laps.Contains(null) ? null : laps.SelectMany(values => values!).ToArray();
        }

        /// <summary>The values a group has for each lap, in the order the first file lists them.</summary>
        public IEnumerable<string> Names(string group) =>
            (Files[0].Root[group] as JsonObject)?.Select(field => field.Key).ToList() ?? [];

        /// <summary>The different values a setting has among the files, as they are written.</summary>
        public string[] Values(string name) =>
            Files.Select(file => file.Root[name]?.ToJsonString()).OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
    }

    public static int Run(ParsedArgs parsed, CommandContext context)
    {
        if (parsed.Positional.Count != 2)
        {
            throw new CliException("profile-diff takes two files: the measurement before the change and the one after it.", 2);
        }

        var by = parsed.Option("by") ?? "self";

        if (by is not ("self" or "total"))
        {
            throw new CliException($"--by is self or total, not '{by}'.", 2);
        }

        var top = Top(parsed.Option("top"));
        var before = ReadSide(context, parsed, "before", parsed.Positional[0], by);
        var after = ReadSide(context, parsed, "after", parsed.Positional[1], by);

        var rows = before.Markers.Keys.Union(after.Markers.Keys)
            .Select(name => (
                Name: name,
                Before: before.Markers.GetValueOrDefault(name),
                After: after.Markers.GetValueOrDefault(name)))
            .Select(row => (row.Name, row.Before, row.After, Delta: (row.After?.Middle ?? 0) - (row.Before?.Middle ?? 0)))
            .OrderByDescending(row => Math.Abs(row.Delta))
            .ThenBy(row => row.Name, StringComparer.Ordinal)
            .ToList();

        var printed = new JsonObject();

        if (before.Files.Count > 1 || after.Files.Count > 1)
        {
            printed["files"] = new JsonObject { ["before"] = before.Files.Count, ["after"] = after.Files.Count };
        }

        foreach (var group in new[] { "frameMs", "frameMsWithoutFileClosing", "mainThread" })
        {
            var frame = new JsonObject();

            foreach (var name in before.Names(group))
            {
                if (before.Times(group, name) is { } old && after.Times(group, name) is { } now)
                {
                    frame[name] = Describe(new Series(old, null), new Series(now, null));
                }
            }

            if (frame.Count > 0)
            {
                printed[group] = frame;
            }
        }

        var host = new JsonObject();

        foreach (var name in before.Names("host"))
        {
            if (before.Times("host", name) is { } old && after.Times("host", name) is { } now)
            {
                host[name] = new JsonObject { ["before"] = Round(Median(old)), ["after"] = Round(Median(now)) };
            }
        }

        if (host.Count > 0)
        {
            printed["host"] = host;
        }

        var markers = new JsonArray();

        foreach (var row in rows.Take(top))
        {
            var described = new JsonObject { ["marker"] = row.Name };

            foreach (var (key, value) in Describe(row.Before, row.After).ToList())
            {
                described[key] = value?.DeepClone();
            }

            markers.Add((JsonNode)described);
        }

        printed["by"] = by;
        printed["markers"] = markers;
        printed["compared"] = rows.Count;

        var notes = Notes(before, after);

        if (notes.Count > 0)
        {
            printed["notes"] = notes;
        }

        JsonOutput.Print(context.Out, printed, context.Indented);
        return 0;
    }

    private static JsonObject Describe(Series? before, Series? after)
    {
        var delta = (after?.Middle ?? 0) - (before?.Middle ?? 0);
        var described = new JsonObject
        {
            ["before"] = before is null ? null : Round(before.Middle),
            ["after"] = after is null ? null : Round(after.Middle),
            ["deltaMs"] = Round(delta),
        };

        // A name only one side has was not measured on the other, and its own spread is all there is.
        double?[] spreads = [before?.Spread, after?.Spread];

        if (spreads.Max() is { } noise)
        {
            described["noiseMs"] = Round(noise);
            described["withinNoise"] = Math.Abs(delta) <= noise;
        }

        if (before?.Calls is not null || after?.Calls is not null)
        {
            var old = before?.Calls is { } callsBefore ? Median(callsBefore) : 0;
            var now = after?.Calls is { } callsAfter ? Median(callsAfter) : 0;
            described["calls"] = new JsonObject { ["before"] = Round(old), ["after"] = Round(now), ["delta"] = Round(now - old) };
        }

        return described;
    }

    /// <summary>What makes the two files a comparison of something other than the change.</summary>
    private static JsonArray Notes(Side before, Side after)
    {
        var notes = new JsonArray();

        foreach (var (name, meaning) in new[]
        {
            ("codeOptimization", "script times differ for that reason alone"),
            ("renderingThreading", "work moved between the main and the render thread for that reason alone"),
            ("playing", "one of them measured the Editor and not the game"),
            ("frames", "the laps did not cover the same frames"),
            ("warmupLaps", "what is loaded or cached before the laps differs"),
            ("unity", "the Unity versions differ"),
        })
        {
            var old = before.Values(name);
            var now = after.Values(name);

            if (old.Length > 0 && now.Length > 0 && old.Union(now).Count() > 1)
            {
                notes.Add((JsonNode)$"{name} is {string.Join(" and ", old)} before and {string.Join(" and ", now)} after: {meaning}.");
            }
        }

        if (ChangedPackages(before, after) is { Count: > 0 } changed)
        {
            var shown = string.Join(", ", changed.Take(ShownPackages)) + (changed.Count > ShownPackages ? $" and {changed.Count - ShownPackages} more" : "");
            var stale = before.Values("project").Intersect(after.Values("project")).Any()
                ? " Both sides are the same project, where Library/BurstCache can keep the machine code of the other version, with or without errors. Make sure it was deleted when the versions were switched."
                : "";
            notes.Add((JsonNode)$"Packages differ: {shown}.{stale}");
        }

        // The calculation is C# too, so it runs at another speed when the code optimization differs.
        if (before.Values("codeOptimization").Union(after.Values("codeOptimization")).Count() < 2
            && before.Times("host", "referenceMs") is { } referenceBefore && after.Times("host", "referenceMs") is { } referenceAfter
            && Median(referenceBefore) > 0 && Median(referenceAfter) / Median(referenceBefore) - 1 is var slower
            && Math.Abs(slower) > SlowerHost)
        {
            notes.Add((JsonNode)string.Create(CultureInfo.InvariantCulture,
                $"The computer was {Math.Abs(slower):P0} {(slower > 0 ? "slower" : "faster")} after at the same fixed calculation: every time differs for that reason too. Measure again."));
        }

        if (before.Times("host", "otherCores") is { } coresBefore && after.Times("host", "otherCores") is { } coresAfter
            && Math.Abs(Median(coresAfter) - Median(coresBefore)) > BusierHost)
        {
            notes.Add((JsonNode)string.Create(CultureInfo.InvariantCulture,
                $"Other programs used {Median(coresBefore):0.0} cores before and {Median(coresAfter):0.0} after, which can change times too."));
        }

        foreach (var (side, when) in new[] { (before, "before"), (after, "after") })
        {
            var errors = side.Files.SelectMany(file => Numbers(file.Root["loggedErrors"]) ?? []).ToArray();

            if (errors.Sum() > 0)
            {
                var first = side.Files.Select(file => (file.Root["errorMessages"] as JsonArray)?.FirstOrDefault()?["message"])
                    .FirstOrDefault(message => message is not null);

                notes.Add((JsonNode)string.Create(CultureInfo.InvariantCulture,
                    $"{errors.Sum():0} errors were logged in {errors.Count(count => count > 0)} of {errors.Length} laps {when}{(first is null ? "" : $", most often \"{first}\"")}. Code that throws leaves out the rest of its work, so that side can look faster than it is."));
            }

            if (side.Times("host", "gpuMemoryMB") is not { } used || side.Times("host", "gpuMemoryBudgetMB") is not { } budget
                || side.Times("host", "gpuMemoryAllMB") is not { } all || side.Times("host", "gpuMemorySizeMB") is not { } size)
            {
                continue;
            }

            var full = Enumerable.Range(0, used.Length)
                .Where(lap => used[lap] > budget[lap] * FullGpuMemory || all[lap] > size[lap] * FullGpuMemory)
                .ToArray();

            if (full.Length > 0)
            {
                notes.Add((JsonNode)string.Create(CultureInfo.InvariantCulture,
                    $"GPU memory was full in {full.Length} of {used.Length} laps {when}: Unity used {full.Max(lap => used[lap]):0} MB and other programs {full.Max(lap => all[lap] - used[lap]):0} MB of {size[full[0]]:0} MB. Windows then moves resources out of the card, which makes frames wait. Close other programs and measure again."));
            }
        }

        var startedBefore = before.Values("editorStarted");
        var startedAfter = after.Values("editorStarted");

        if (startedBefore.Length > 0 && startedAfter.Length > 0
            && (startedBefore.Length == 1 || startedAfter.Length == 1)
            && startedBefore.Union(startedAfter).Count() > 1)
        {
            notes.Add((JsonNode)("Unity was started again between the files, which changes times too, and one side has a single start: "
                + "noiseMs leaves that out for it. Measure each side in two starts or more and pass the rest with --before and --after."));
        }

        if (before.Markers.Values.Concat(after.Markers.Values).All(series => series.Spread is null))
        {
            notes.Add((JsonNode)"Each side has one lap, so there is no telling a change from the noise. Measure 3 laps or more.");
        }

        return notes;
    }

    /// <summary>The packages whose version differs, with both versions. Files of older versions do not have them.</summary>
    private static List<string> ChangedPackages(Side before, Side after)
    {
        var sides = new[] { before, after }.Select(side => side.Files.Select(file => file.Root["packages"]).OfType<JsonObject>().ToList()).ToArray();

        if (sides.Any(side => side.Count == 0))
        {
            return [];
        }

        string Versions(List<JsonObject> side, string name) => string.Join(" and ", side
            .Select(packages => packages[name]?.ToString() ?? "none").Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));

        return sides.SelectMany(side => side).SelectMany(packages => packages.Select(package => package.Key))
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
            .Select(name => (Name: name, Before: Versions(sides[0], name), After: Versions(sides[1], name)))
            .Where(package => package.Before != package.After)
            .Select(package => $"{package.Name} ({package.Before} before, {package.After} after)")
            .ToList();
    }

    private static Side ReadSide(CommandContext context, ParsedArgs parsed, string option, string first, string by)
    {
        if (parsed.HasFlag(option))
        {
            throw new CliException($"--{option} takes one more file of that side.", 2);
        }

        var files = parsed.Repeats.GetValueOrDefault(option, []).Prepend(first).Select(path => Read(context, path, by)).ToList();
        var markers = new Dictionary<string, Series>(StringComparer.Ordinal);

        foreach (var name in files.SelectMany(file => file.Markers.Keys).Distinct(StringComparer.Ordinal))
        {
            // A marker a file does not have did not run in any of its laps.
            var laps = files.Select(file => file.Markers.GetValueOrDefault(name) ?? new Series(new double[file.Laps], new double[file.Laps])).ToList();
            var counted = files.Any(file => file.Markers.GetValueOrDefault(name)?.Calls is not null);
            markers[name] = new Series(
                laps.SelectMany(series => series.Milliseconds).ToArray(),
                counted ? laps.SelectMany(series => series.Calls ?? []).ToArray() : null);
        }

        return new Side(files, markers);
    }

    private static Measurement Read(CommandContext context, string path, string by)
    {
        JsonObject? root;

        try
        {
            root = JsonNode.Parse(File.ReadAllText(Path.Combine(context.WorkingDirectory, path))) as JsonObject;
        }
        catch (JsonException e)
        {
            throw new CliException($"'{path}' is not JSON ({e.Message}).", 2);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new CliException($"'{path}' could not be read ({e.Message}).", 2);
        }

        var markers = new Dictionary<string, Series>(StringComparer.Ordinal);

        foreach (var (name, value) in root?["markers"] as JsonObject ?? root ?? [])
        {
            var fields = value as JsonObject;
            var times = fields is null
                ? Numbers(value)
                : Numbers(fields[by == "total" ? "totalMs" : "selfMs"]) ?? Numbers(fields["selfMs"]);

            if (times is not null)
            {
                markers[name] = new Series(times, Numbers(fields?["calls"]));
            }
        }

        return markers.Count > 0
            ? new Measurement(root!, markers)
            : throw new CliException(
                $"'{path}' holds no measurement. It takes what McpSnippet.Measure saved, or {{\"name\": [ms, ms, ms]}} with one value per lap.", 2);
    }

    private static double[]? Numbers(JsonNode? node)
    {
        if (node is not JsonArray { Count: > 0 } array)
        {
            return null;
        }

        var numbers = new double[array.Count];

        for (var i = 0; i < numbers.Length; i++)
        {
            if (array[i] is not JsonValue value || !value.TryGetValue(out numbers[i]))
            {
                return null;
            }
        }

        return numbers;
    }

    private static int Top(string? value)
    {
        if (value is null)
        {
            return DefaultTop;
        }

        return int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var top) && top > 0
            ? top
            : throw new CliException($"--top expects a whole number above 0, not '{value}'.", 2);
    }

    private static double Median(double[] values)
    {
        var sorted = values.Order().ToArray();
        var middle = sorted.Length / 2;
        return sorted.Length % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
    }

    private static double Round(double value) => Math.Round(value, 3);
}
