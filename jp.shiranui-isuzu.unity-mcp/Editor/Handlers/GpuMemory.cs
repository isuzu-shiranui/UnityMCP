using System;
using System.Runtime.InteropServices;

using UnityEngine;

namespace UnityMCP.Editor.Handlers
{
    /// <summary>
    /// How much memory of the graphics card this process and all programs together use. Once the card
    /// is full, Windows moves resources out of it, and frames wait for them to come back.
    /// </summary>
    internal readonly struct GpuMemory
    {
        // Positions in the virtual tables of the interfaces, which dxgi.h and dxgi1_4.h fix.
        private const int QueryInterfaceSlot = 0;
        private const int EnumAdaptersSlot = 7;
        private const int GetDescSlot = 8;
        private const int QueryVideoMemoryInfoSlot = 14;

        private const uint FormatLarge = 0x400;

        private static readonly Guid Factory = new("770aae78-f26f-4dba-a829-253c83d1b387");
        private static readonly Guid Adapter3 = new("645967a4-1392-4310-a798-8053ce3e93fd");

        private GpuMemory(ulong used, ulong budget, ulong all, ulong size)
        {
            this.UsedMB = used / 1048576.0;
            this.BudgetMB = budget / 1048576.0;
            this.AllMB = all / 1048576.0;
            this.SizeMB = size / 1048576.0;
        }

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int QueryInterface(IntPtr self, ref Guid type, out IntPtr result);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int EnumAdapters(IntPtr self, uint index, out IntPtr adapter);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int GetDesc(IntPtr self, out Description description);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int QueryVideoMemoryInfo(IntPtr self, uint node, int segment, out Info info);

        public double UsedMB { get; }

        /// <summary>What Windows lets this process use. It can stay near the size of the card while other programs hold gigabytes.</summary>
        public double BudgetMB { get; }

        /// <summary>What all programs together use.</summary>
        public double AllMB { get; }

        public double SizeMB { get; }

        /// <summary>The part in use, of the budget or of the card, whichever is fuller.</summary>
        public double Filled => Math.Max(this.UsedMB / this.BudgetMB, this.AllMB / this.SizeMB);

        /// <summary>Reads the card Unity draws with, or null where the system does not tell.</summary>
        public static GpuMemory? Read()
        {
            if (Application.platform != RuntimePlatform.WindowsEditor)
            {
                return null;
            }

            var type = Factory;

            if (CreateDXGIFactory1(ref type, out var factory) < 0)
            {
                return null;
            }

            try
            {
                GpuMemory? found = null;
                var enumerate = Method<EnumAdapters>(factory, EnumAdaptersSlot);

                for (var i = 0u; enumerate(factory, i, out var adapter) >= 0; i++)
                {
                    try
                    {
                        // Of two cards of one model, Unity draws with the one it uses more of.
                        if (IsUnitys(adapter, out var description) && Read(adapter, description) is { } memory && !(found?.UsedMB >= memory.UsedMB))
                        {
                            found = memory;
                        }
                    }
                    finally
                    {
                        Marshal.Release(adapter);
                    }
                }

                return found;
            }
            finally
            {
                Marshal.Release(factory);
            }
        }

        private static bool IsUnitys(IntPtr adapter, out Description description) =>
            Method<GetDesc>(adapter, GetDescSlot)(adapter, out description) >= 0
            && description.Vendor == (uint)SystemInfo.graphicsDeviceVendorID
            && description.Device == (uint)SystemInfo.graphicsDeviceID;

        private static GpuMemory? Read(IntPtr adapter, in Description description)
        {
            var type = Adapter3;

            if (Method<QueryInterface>(adapter, QueryInterfaceSlot)(adapter, ref type, out var adapter3) < 0)
            {
                return null;
            }

            try
            {
                // Segment 0 is the memory of the card itself.
                if (Method<QueryVideoMemoryInfo>(adapter3, QueryVideoMemoryInfoSlot)(adapter3, 0, 0, out var info) < 0 || info.Budget == 0
                    || AllUsed(description) is not { } all)
                {
                    return null;
                }

                return new GpuMemory(info.CurrentUsage, info.Budget, all, description.DedicatedVideoMemory.ToUInt64());
            }
            finally
            {
                Marshal.Release(adapter3);
            }
        }

        /// <summary>What Task Manager shows as dedicated GPU memory, in bytes, or null.</summary>
        private static ulong? AllUsed(in Description description)
        {
            if (PdhOpenQuery(null, IntPtr.Zero, out var query) != 0)
            {
                return null;
            }

            try
            {
                var path = $@"\GPU Adapter Memory(luid_0x{description.LuidHigh:X8}_0x{description.LuidLow:X8}_phys_0)\Dedicated Usage";

                return PdhAddEnglishCounter(query, path, IntPtr.Zero, out var counter) == 0
                    && PdhCollectQueryData(query) == 0
                    && PdhGetFormattedCounterValue(counter, FormatLarge, IntPtr.Zero, out var value) == 0
                    ? (ulong?)value.Large
                    : null;
            }
            finally
            {
                PdhCloseQuery(query);
            }
        }

        private static T Method<T>(IntPtr instance, int slot)
            where T : Delegate =>
            Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(instance), slot * IntPtr.Size));

        [DllImport("dxgi.dll")]
        private static extern int CreateDXGIFactory1(ref Guid type, out IntPtr factory);

        [DllImport("pdh.dll", EntryPoint = "PdhOpenQueryW", CharSet = CharSet.Unicode)]
        private static extern uint PdhOpenQuery(string source, IntPtr userData, out IntPtr query);

        [DllImport("pdh.dll", EntryPoint = "PdhAddEnglishCounterW", CharSet = CharSet.Unicode)]
        private static extern uint PdhAddEnglishCounter(IntPtr query, string path, IntPtr userData, out IntPtr counter);

        [DllImport("pdh.dll")]
        private static extern uint PdhCollectQueryData(IntPtr query);

        [DllImport("pdh.dll")]
        private static extern uint PdhGetFormattedCounterValue(IntPtr counter, uint format, IntPtr type, out CounterValue value);

        [DllImport("pdh.dll")]
        private static extern uint PdhCloseQuery(IntPtr query);

        /// <summary>PDH_FMT_COUNTERVALUE.</summary>
        [StructLayout(LayoutKind.Explicit, Size = 16)]
        private struct CounterValue
        {
            [FieldOffset(0)]
            public uint Status;

            [FieldOffset(8)]
            public long Large;
        }

        /// <summary>DXGI_ADAPTER_DESC.</summary>
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct Description
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string Name;

            public uint Vendor;
            public uint Device;
            public uint SubSystem;
            public uint Revision;
            public UIntPtr DedicatedVideoMemory;
            public UIntPtr DedicatedSystemMemory;
            public UIntPtr SharedSystemMemory;
            public uint LuidLow;
            public int LuidHigh;
        }

        /// <summary>DXGI_QUERY_VIDEO_MEMORY_INFO.</summary>
        [StructLayout(LayoutKind.Sequential)]
        private struct Info
        {
            public ulong Budget;
            public ulong CurrentUsage;
            public ulong AvailableForReservation;
            public ulong CurrentReservation;
        }
    }
}
