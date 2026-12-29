using System.Globalization;

namespace IsuzuUnityCli.Gpu;

/// <summary>One instance of a Windows performance counter, such as one engine used by one process.</summary>
public readonly record struct CounterSample(string Instance, double Value);

/// <summary>A graphics card as DXGI describes it.</summary>
public sealed record AdapterInfo(string Luid, string Name, ulong DedicatedBytes, ulong SharedBytes);

/// <summary>What Windows reported in one sampling interval, before it is put together.</summary>
public sealed record RawGpuReading(
    IReadOnlyList<AdapterInfo> Adapters,
    IReadOnlyList<CounterSample> Engines,
    IReadOnlyList<CounterSample> AdapterDedicated,
    IReadOnlyList<CounterSample> AdapterShared,
    IReadOnlyList<CounterSample> ProcessDedicated,
    ulong CommitUsedBytes,
    ulong CommitLimitBytes);

public sealed record GpuProcess(int Pid, double Utilization, string? Engine, ulong DedicatedBytes);

public sealed record GpuUse(
    AdapterInfo Adapter,
    double Utilization,
    string? Engine,
    ulong DedicatedUsedBytes,
    ulong SharedUsedBytes,
    IReadOnlyList<GpuProcess> Processes)
{
    public ulong DedicatedFreeBytes =>
        Adapter.DedicatedBytes > DedicatedUsedBytes ? Adapter.DedicatedBytes - DedicatedUsedBytes : 0;
}

/// <summary>Puts the counters together per card and per process.</summary>
public static class GpuReading
{
    /// <remarks>
    /// The engines of a card run side by side, so their percentages do not add up to a load of the
    /// card. As in Task Manager, an engine's load is the sum over processes and the card's is that
    /// of its busiest engine.
    /// </remarks>
    public static IReadOnlyList<GpuUse> Summarize(RawGpuReading raw)
    {
        var engines = raw.Engines.Select(sample => (Key: InstanceKey.Parse(sample.Instance), sample.Value)).ToList();
        var memory = raw.ProcessDedicated.Select(sample => (Key: InstanceKey.Parse(sample.Instance), sample.Value)).ToList();

        var cards = raw.Adapters.Select(adapter =>
        {
            var own = engines.Where(engine => engine.Key.Luid == adapter.Luid).ToList();
            var (load, busiest) = Busiest(own);
            var held = memory.Where(sample => sample.Key.Luid == adapter.Luid)
                .GroupBy(sample => sample.Key.Pid)
                .ToDictionary(group => group.Key, group => Bytes(group.Sum(sample => sample.Value)));

            var processes = own.Select(engine => engine.Key.Pid).Union(held.Keys)
                .Select(pid =>
                {
                    var (used, engine) = Busiest(own.Where(sample => sample.Key.Pid == pid));
                    return new GpuProcess(pid, used, engine, held.GetValueOrDefault(pid));
                })
                .OrderByDescending(process => process.Utilization)
                .ThenByDescending(process => process.DedicatedBytes)
                .ToList();

            return new GpuUse(
                adapter, load, busiest, Total(raw.AdapterDedicated, adapter), Total(raw.AdapterShared, adapter), processes);
        }).ToList();

        // A virtual display driver lists the card it renders on once more, under a LUID nothing runs on.
        return cards.Where(card => !Unused(card) || !cards.Any(other =>
            other != card && other.Adapter.Name == card.Adapter.Name && !Unused(other))).ToList();
    }

    private static bool Unused(GpuUse card) =>
        card.DedicatedUsedBytes == 0 && card.SharedUsedBytes == 0 && card.Processes.Count == 0;

    private static (double Load, string? Engine) Busiest(IEnumerable<(InstanceKey Key, double Value)> engines)
    {
        var busiest = engines.GroupBy(engine => engine.Key.Engine)
            .Select(group => (Load: group.Sum(engine => engine.Value), Type: group.First().Key.EngineType))
            .OrderByDescending(engine => engine.Load)
            .FirstOrDefault();

        // Two readings of a counter are never exactly one interval apart, so a full load can read above 100.
        return busiest.Load > 0 ? (Math.Min(busiest.Load, 100), busiest.Type) : (0, null);
    }

    private static ulong Total(IEnumerable<CounterSample> samples, AdapterInfo adapter) =>
        Bytes(samples.Where(sample => InstanceKey.Parse(sample.Instance).Luid == adapter.Luid).Sum(sample => sample.Value));

    private static ulong Bytes(double value) => value > 0 ? (ulong)value : 0;
}

/// <summary>
/// The parts of an instance name such as
/// <c>pid_29820_luid_0x00000000_0x0001C18F_phys_0_eng_10_engtype_Graphics_1</c>.
/// </summary>
public readonly record struct InstanceKey(int Pid, string Luid, string Engine, string EngineType)
{
    public static InstanceKey Parse(string instance)
    {
        var name = instance.ToLowerInvariant();
        var pid = name.StartsWith("pid_", StringComparison.Ordinal) ? name[4..].Split('_')[0] : "";

        return new InstanceKey(
            int.TryParse(pid, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : 0,
            string.Join('_', After(name, "luid_").Split('_').Take(2)),
            After(name, "_phys_").Split('_')[0] + "/" + After(name, "_eng_").Split('_')[0],
            After(name, "_engtype_"));
    }

    public static string LuidOf(int high, uint low) => $"0x{high:x8}_0x{low:x8}";

    private static string After(string name, string marker)
    {
        var at = name.IndexOf(marker, StringComparison.Ordinal);
        return at < 0 ? "" : name[(at + marker.Length)..];
    }
}
