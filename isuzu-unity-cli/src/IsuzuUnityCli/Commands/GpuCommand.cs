using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using IsuzuUnityCli.Cli;
using IsuzuUnityCli.Gpu;

namespace IsuzuUnityCli.Commands;

/// <summary>Shows how busy the graphics cards are and by whom, or waits until they are free.</summary>
/// <remarks>
/// It needs no Editor: the question comes before Unity is started for a measurement or a capture,
/// so that it does not disturb, and is not disturbed by, a game or another measurement.
/// </remarks>
public static class GpuCommand
{
    private const double DefaultBelow = 20;
    private const double DefaultWait = 300;
    private const int SteadyReadings = 5;
    private const int MaxProcesses = 8;
    private const ulong Megabyte = 1024 * 1024;

    public static async Task<int> Run(
        ParsedArgs parsed,
        CommandContext context,
        Func<RawGpuReading>? read = null,
        int intervalMs = 1000,
        Func<int, string?>? nameOf = null)
    {
        var wait = parsed.HasFlag("wait");
        var below = Number(parsed, "below", DefaultBelow, 100);
        var free = Number(parsed, "free-memory", 0, 1024 * 1024);
        var freeCommit = Number(parsed, "free-commit", 0, 1024 * 1024);
        var timeout = WaitCommand.Seconds(parsed.Option("timeout"), DefaultWait);
        string[] conditions = ["below", "free-memory", "free-commit", "timeout"];

        if (!wait && conditions.FirstOrDefault(name => parsed.Option(name) is not null) is { } alone)
        {
            throw new CliException($"--{alone} says what --wait waits for. Add --wait.", 2);
        }

        IDisposable? opened = null;

        if (read is null)
        {
            if (!OperatingSystem.IsWindows())
            {
                throw new CliException("gpu reads the performance counters of Windows, and this is not Windows.", 1);
            }

            var sampler = new WindowsGpuSampler();
            opened = sampler;
            read = sampler.Read;
        }

        using var sampling = opened;
        var waited = Stopwatch.StartNew();
        var steady = 0;

        while (true)
        {
            await Task.Delay(intervalMs, context.Cancellation);

            var raw = read();
            var cards = Chosen(GpuReading.Summarize(raw), parsed.Option("adapter"));
            var busy = wait
                ? cards.Select(card => Busy(card, below, free)).FirstOrDefault(reason => reason is not null)
                    ?? ShortOfCommit(raw, freeCommit)
                : null;

            // A game between two scenes or an Editor between two frames is idle for a moment.
            steady = busy is null ? steady + 1 : 0;
            var done = !wait || steady >= SteadyReadings;

            if (!done && waited.Elapsed.TotalSeconds < timeout)
            {
                continue;
            }

            Print(context, raw, cards, nameOf ?? ProcessName);

            if (done)
            {
                return 0;
            }

            context.Err.WriteLine(
                $"Not free after {timeout.ToString("0.###", CultureInfo.InvariantCulture)}s. "
                + (busy ?? $"It has been free for fewer than {SteadyReadings} readings in a row."));
            return EditorHold.TimedOut;
        }
    }

    private static string? Busy(GpuUse card, double below, double free)
    {
        if (card.Utilization >= below)
        {
            return string.Create(
                CultureInfo.InvariantCulture, $"{card.Adapter.Name} is at {Round(card.Utilization)}%, and free is below {below}%.");
        }

        var left = card.DedicatedFreeBytes / Megabyte;
        return left < free
            ? string.Create(CultureInfo.InvariantCulture, $"{card.Adapter.Name} has {left} MB free, and --free-memory asks for {free}.")
            : null;
    }

    private static string? ShortOfCommit(RawGpuReading raw, double free)
    {
        if (free == 0)
        {
            return null;
        }

        if (raw.CommitLimitBytes == 0)
        {
            throw new CliException("Windows does not report its commit, which --free-commit waits for.", 1);
        }

        var left = Left(raw.CommitUsedBytes, raw.CommitLimitBytes);
        return left < free
            ? string.Create(CultureInfo.InvariantCulture, $"Windows has {left} MB of commit free, and --free-commit asks for {free}.")
            : null;
    }

    private static List<GpuUse> Chosen(IReadOnlyList<GpuUse> cards, string? name)
    {
        if (cards.Count == 0)
        {
            throw new CliException("Windows reports no graphics card.", 1);
        }

        var chosen = cards
            .Where(card => name is null || card.Adapter.Name.Contains(name, StringComparison.OrdinalIgnoreCase))
            .ToList();

        return chosen.Count > 0
            ? chosen
            : throw new CliException(
                $"No graphics card is named '{name}'. There is {string.Join(", ", cards.Select(card => card.Adapter.Name))}.", 2);
    }

    private static void Print(CommandContext context, RawGpuReading raw, List<GpuUse> cards, Func<int, string?> nameOf)
    {
        var gpus = new JsonArray();

        foreach (var card in cards)
        {
            gpus.Add((JsonNode)Describe(card, nameOf));
        }

        var printed = new JsonObject { ["gpus"] = gpus };

        if (raw.CommitLimitBytes > 0)
        {
            printed["commitMB"] = Memory(raw.CommitUsedBytes, raw.CommitLimitBytes);
        }

        JsonOutput.Print(context.Out, printed, context.Indented);
    }

    private static JsonObject Describe(GpuUse card, Func<int, string?> nameOf)
    {
        var processes = new JsonArray();

        foreach (var process in card.Processes
            .Where(process => process.Utilization >= 1 || process.DedicatedBytes >= 100 * Megabyte)
            .Take(MaxProcesses))
        {
            processes.Add((JsonNode)new JsonObject
            {
                ["pid"] = process.Pid,
                ["name"] = nameOf(process.Pid),
                ["utilization"] = Round(process.Utilization),
                ["dedicatedMB"] = process.DedicatedBytes / Megabyte,
            });
        }

        return new JsonObject
        {
            ["name"] = card.Adapter.Name,
            ["utilization"] = Round(card.Utilization),
            ["engine"] = card.Engine,
            ["dedicatedMB"] = Memory(card.DedicatedUsedBytes, card.Adapter.DedicatedBytes),
            ["sharedMB"] = Memory(card.SharedUsedBytes, card.Adapter.SharedBytes),
            ["processes"] = processes,
        };
    }

    private static JsonObject Memory(ulong used, ulong total) => new()
    {
        ["used"] = used / Megabyte,
        ["total"] = total / Megabyte,
        ["free"] = Left(used, total),
    };

    private static ulong Left(ulong used, ulong total) => (total > used ? total - used : 0) / Megabyte;

    private static string? ProcessName(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return process.ProcessName;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    private static double Number(ParsedArgs parsed, string name, double fallback, double most)
    {
        if (parsed.Option(name) is not { } value)
        {
            return fallback;
        }

        if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
            || !(number > 0 && number <= most))
        {
            throw new CliException($"--{name} expects a number above 0 and at most {most}, not '{value}'.", 2);
        }

        return number;
    }

    private static double Round(double value) => Math.Round(value, 1);
}
