using System.Text.Json.Nodes;
using IsuzuUnityCli.Cli;
using IsuzuUnityCli.Commands;
using IsuzuUnityCli.Gpu;
using Xunit;

namespace IsuzuUnityCli.Tests;

public sealed class GpuCommandTests
{
    private const string Card = "luid_0x00000000_0x0001C18F_phys_0";
    private const string OtherCard = "luid_0x00000000_0x0001F878_phys_0";
    private const ulong Megabyte = 1024 * 1024;

    private readonly StringWriter _out = new();
    private readonly StringWriter _err = new();

    private static RawGpuReading Reading(double load, double usedMegabytes = 1000) => new(
        [
            new AdapterInfo(InstanceKey.LuidOf(0, 0x1c18f), "Big Card", 16000 * Megabyte, 32000 * Megabyte),
            new AdapterInfo(InstanceKey.LuidOf(0, 0x1f878), "Small Card", 6000 * Megabyte, 32000 * Megabyte),
        ],
        [
            new CounterSample($"pid_10_{Card}_eng_0_engtype_3D", load),
            new CounterSample($"pid_20_{Card}_eng_0_engtype_3D", 5),
            new CounterSample($"pid_20_{Card}_eng_3_engtype_Copy", 4),
        ],
        [new CounterSample(Card, usedMegabytes * Megabyte), new CounterSample(OtherCard, 200d * Megabyte)],
        [new CounterSample(Card, 300d * Megabyte)],
        [
            new CounterSample($"pid_10_{Card}", 700d * Megabyte),
            new CounterSample($"pid_30_{Card}", 5d * Megabyte),
        ],
        40000 * Megabyte,
        64000 * Megabyte);

    private Task<int> Run(Func<RawGpuReading> read, params string[] argv) =>
        GpuCommand.Run(
            ArgParser.Parse(["gpu", .. argv]), new CommandContext { Out = _out, Err = _err }, read, intervalMs: 1, pid => $"p{pid}");

    [Fact]
    public async Task ProcessesAddUpWithinAnEngineAndEnginesDoNot()
    {
        Assert.Equal(0, await Run(() => Reading(30)));

        var printed = JsonNode.Parse(_out.ToString())!;
        var card = printed["gpus"]![0]!;
        Assert.Equal(35, card["utilization"]!.GetValue<double>());
        Assert.Equal("3d", card["engine"]!.GetValue<string>());
        Assert.Equal(15000, card["dedicatedMB"]!["free"]!.GetValue<long>());
        Assert.Equal(300, card["sharedMB"]!["used"]!.GetValue<long>());
        Assert.Equal(24000, printed["commitMB"]!["free"]!.GetValue<long>());
    }

    [Fact]
    public async Task OnlyProcessesThatMatterAreNamedBusiestFirst()
    {
        Assert.Equal(0, await Run(() => Reading(30)));

        var processes = JsonNode.Parse(_out.ToString())!["gpus"]![0]!["processes"]!.AsArray();
        Assert.Equal(["p10", "p20"], processes.Select(process => process!["name"]!.GetValue<string>()));
        Assert.Equal(700, processes[0]!["dedicatedMB"]!.GetValue<long>());
    }

    [Fact]
    public async Task ACardWithNothingRunningReadsAsIdle()
    {
        Assert.Equal(0, await Run(() => Reading(30), "--adapter", "small"));

        var card = Assert.Single(JsonNode.Parse(_out.ToString())!["gpus"]!.AsArray())!;
        Assert.Equal(0, card["utilization"]!.GetValue<double>());
        Assert.Null(card["engine"]);
    }

    [Fact]
    public void ACardAVirtualDisplayListsAgainIsLeftOut()
    {
        var raw = Reading(30);
        var again = raw.Adapters[0] with { Luid = InstanceKey.LuidOf(0, 0x99999) };

        Assert.Equal(
            ["Big Card", "Small Card"],
            GpuReading.Summarize(raw with { Adapters = [.. raw.Adapters, again] }).Select(card => card.Adapter.Name));
    }

    [Fact]
    public async Task AMomentOfIdlenessDoesNotEndTheWait()
    {
        var reads = 0;

        Assert.Equal(0, await Run(() => Reading(++reads is 1 or 4 ? 90 : 0), "--wait"));
        Assert.Equal(9, reads);
    }

    [Fact]
    public async Task ABusyCardRunsTheWaitOutAndIsNamed()
    {
        Assert.Equal(4, await Run(() => Reading(90), "--wait", "--timeout", "0.05"));
        Assert.Contains("Big Card is at 95%", _err.ToString());
    }

    [Fact]
    public async Task TooLittleFreeMemoryKeepsTheWaitGoing()
    {
        Assert.Equal(4, await Run(() => Reading(0, 15000), "--wait", "--free-memory", "4000", "--timeout", "0.05", "--adapter", "big"));
        Assert.Contains("1000 MB free", _err.ToString());
    }

    [Theory]
    [InlineData("24000", 0)]
    [InlineData("24001", 4)]
    public async Task TheMachineNeedsRoomForTheEditorAboutToOpen(string megabytes, int exitCode)
    {
        Assert.Equal(exitCode, await Run(() => Reading(0), "--wait", "--free-commit", megabytes, "--timeout", exitCode == 0 ? "30" : "0.05"));
        Assert.Equal(exitCode != 0, _err.ToString().Contains("24000 MB of commit free"));
    }

    [Fact]
    public async Task AMachineThatHidesItsCommitIsNotWaitedFor()
    {
        var refused = await Assert.ThrowsAsync<CliException>(
            () => Run(() => Reading(0) with { CommitLimitBytes = 0 }, "--wait", "--free-commit", "10"));
        Assert.Equal(1, refused.ExitCode);
    }

    [Theory]
    [InlineData("--free-commit", "10")]
    [InlineData("--below", "10")]
    [InlineData("--wait", "--below", "0")]
    [InlineData("--wait", "--below", "101")]
    [InlineData("--wait", "--free-memory", "lots")]
    [InlineData("--adapter", "nothing like it")]
    public async Task AnOptionThatCannotBeMeantIsRefused(params string[] argv)
    {
        var refused = await Assert.ThrowsAsync<CliException>(() => Run(() => Reading(0), argv));
        Assert.Equal(2, refused.ExitCode);
    }

    [Theory]
    [InlineData("pid_29820_luid_0x00000000_0x0001C18F_phys_0_eng_10_engtype_Graphics_1", 29820, "0/10", "graphics_1")]
    [InlineData("luid_0x00000000_0x0001C18F_phys_0", 0, "0/", "")]
    public void AnInstanceNameIsTakenApart(string instance, int pid, string engine, string type)
    {
        Assert.Equal(new InstanceKey(pid, "0x00000000_0x0001c18f", engine, type), InstanceKey.Parse(instance));
    }

    [Fact]
    public void TheCountersOfThisMachineCanBeRead()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            using var sampler = new WindowsGpuSampler();
            var raw = sampler.Read();
            Assert.True(raw.CommitLimitBytes > raw.CommitUsedBytes);
        }
        catch (CliException e)
        {
            // A machine without a graphics card, such as a CI runner, has no GPU counters.
            Assert.Contains("GPU counters", e.Message);
        }
    }
}
