using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using IsuzuUnityCli.Cli;

namespace IsuzuUnityCli.Gpu;

/// <summary>Reads the counters Task Manager shows, which every vendor's driver fills in.</summary>
[SupportedOSPlatform("windows")]
public sealed unsafe partial class WindowsGpuSampler : IDisposable
{
    private const uint FormatDouble = 0x00000200;
    private const uint FormatNoCap100 = 0x00008000;
    private const uint MoreData = 0x800007D2;
    private const uint SoftwareAdapter = 2;

    private readonly IReadOnlyList<AdapterInfo> _adapters = ReadAdapters();
    private readonly nint _engines;
    private readonly nint _adapterDedicated;
    private readonly nint _adapterShared;
    private readonly nint _processDedicated;
    private nint _query;

    public WindowsGpuSampler()
    {
        Check(PdhOpenQueryW(null, 0, out _query));

        try
        {
            _engines = Add(@"\GPU Engine(*)\Utilization Percentage");
            _adapterDedicated = Add(@"\GPU Adapter Memory(*)\Dedicated Usage");
            _adapterShared = Add(@"\GPU Adapter Memory(*)\Shared Usage");
            _processDedicated = Add(@"\GPU Process Memory(*)\Dedicated Usage");
            Check(PdhCollectQueryData(_query));
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>The use since the previous read, or since this was created.</summary>
    public RawGpuReading Read()
    {
        Check(PdhCollectQueryData(_query));

        var info = new PerformanceInformation { Size = (uint)sizeof(PerformanceInformation) };
        var known = K32GetPerformanceInfo(ref info, info.Size) != 0;

        return new RawGpuReading(
            _adapters,
            Values(_engines),
            Values(_adapterDedicated),
            Values(_adapterShared),
            Values(_processDedicated),
            known ? (ulong)info.CommitTotal * info.PageSize : 0,
            known ? (ulong)info.CommitLimit * info.PageSize : 0);
    }

    public void Dispose()
    {
        if (_query != 0)
        {
            _ = PdhCloseQuery(_query);
            _query = 0;
        }
    }

    private nint Add(string path)
    {
        // The English form: counter names are translated on a localized Windows.
        Check(PdhAddEnglishCounterW(_query, path, 0, out var counter));
        return counter;
    }

    private static List<CounterSample> Values(nint counter)
    {
        var values = new List<CounterSample>();
        byte[] buffer = [];

        while (true)
        {
            var size = (uint)buffer.Length;

            fixed (byte* start = buffer)
            {
                var status = PdhGetFormattedCounterArrayW(counter, FormatDouble | FormatNoCap100, ref size, out var count, start);

                if (status == MoreData)
                {
                    buffer = new byte[size];
                    continue;
                }

                // No process uses the GPU, or none did over this interval.
                if (status != 0 || start is null)
                {
                    return values;
                }

                var items = (CounterItem*)start;

                for (var i = 0; i < count; i++)
                {
                    // 0 is valid data and 1 is new data; the rest is an instance that has just come or gone.
                    if (items[i].Status <= 1)
                    {
                        values.Add(new CounterSample(new string(items[i].Name), items[i].Value));
                    }
                }

                return values;
            }
        }
    }

    private static List<AdapterInfo> ReadAdapters()
    {
        var adapters = new List<AdapterInfo>();
        var id = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");

        if (CreateDXGIFactory1(in id, out var factory) < 0)
        {
            return adapters;
        }

        // Slots of the COM tables: IDXGIFactory1::EnumAdapters1 is 12, IDXGIAdapter1::GetDesc1 is 10, Release is 2.
        var enumerate = (delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)(*(void***)factory)[12];

        for (uint index = 0; ; index++)
        {
            nint adapter;

            if (enumerate(factory, index, &adapter) < 0)
            {
                break;
            }

            AdapterDescription description;
            var describe = (delegate* unmanaged[Stdcall]<nint, AdapterDescription*, int>)(*(void***)adapter)[10];

            if (describe(adapter, &description) >= 0 && (description.Flags & SoftwareAdapter) == 0)
            {
                var luid = InstanceKey.LuidOf(description.LuidHigh, description.LuidLow);

                if (adapters.All(known => known.Luid != luid))
                {
                    adapters.Add(new AdapterInfo(
                        luid, new string(description.Name), description.DedicatedVideoMemory, description.SharedSystemMemory));
                }
            }

            Release(adapter);
        }

        Release(factory);
        return adapters;
    }

    private static void Release(nint instance) =>
        ((delegate* unmanaged[Stdcall]<nint, uint>)(*(void***)instance)[2])(instance);

    private static void Check(uint status)
    {
        if (status != 0)
        {
            throw new CliException($"Windows did not give the GPU counters (PDH 0x{status:X8}). They need Windows 10 1709 or later.", 1);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CounterItem
    {
        public char* Name;
        public uint Status;
        public double Value;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct AdapterDescription
    {
        public fixed char Name[128];
        public uint VendorId;
        public uint DeviceId;
        public uint SubSysId;
        public uint Revision;
        public nuint DedicatedVideoMemory;
        public nuint DedicatedSystemMemory;
        public nuint SharedSystemMemory;
        public uint LuidLow;
        public int LuidHigh;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PerformanceInformation
    {
        public uint Size;
        public nuint CommitTotal;
        public nuint CommitLimit;
        public nuint CommitPeak;
        public nuint PhysicalTotal;
        public nuint PhysicalAvailable;
        public nuint SystemCache;
        public nuint KernelTotal;
        public nuint KernelPaged;
        public nuint KernelNonpaged;
        public nuint PageSize;
        public uint HandleCount;
        public uint ProcessCount;
        public uint ThreadCount;
    }

    [LibraryImport("pdh.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint PdhOpenQueryW(string? source, nint userData, out nint query);

    [LibraryImport("pdh.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint PdhAddEnglishCounterW(nint query, string path, nint userData, out nint counter);

    [LibraryImport("pdh.dll")]
    private static partial uint PdhCollectQueryData(nint query);

    [LibraryImport("pdh.dll")]
    private static partial uint PdhGetFormattedCounterArrayW(nint counter, uint format, ref uint size, out uint count, byte* buffer);

    [LibraryImport("pdh.dll")]
    private static partial uint PdhCloseQuery(nint query);

    [LibraryImport("dxgi.dll")]
    private static partial int CreateDXGIFactory1(in Guid id, out nint factory);

    [LibraryImport("kernel32.dll")]
    private static partial int K32GetPerformanceInfo(ref PerformanceInformation info, uint size);
}
