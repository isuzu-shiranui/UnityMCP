using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace IsuzuUnityCli.Imaging;

/// <summary>The checksum at the end of a zlib stream.</summary>
internal static class Adler32
{
    public const uint Seed = 1;

    private const uint Prime = 65521;

    /// <summary>As many bytes as the 16-bit column sums below can hold.</summary>
    private const int Run = 256 * 16;

    public static uint Add(uint checksum, ReadOnlySpan<byte> data)
    {
        uint low = checksum & 0xFFFF, high = checksum >> 16;

        while (data.Length >= 16)
        {
            var run = MemoryMarshal.Cast<byte, Vector128<byte>>(data[..Math.Min(data.Length, Run)]);
            var firstColumns = Vector128<ushort>.Zero;
            var lastColumns = Vector128<ushort>.Zero;
            var sum = Vector128<uint>.Zero;
            var sumOfSums = Vector128<uint>.Zero;

            foreach (var block in run)
            {
                var first = Vector128.WidenLower(block);
                var last = Vector128.WidenUpper(block);
                sumOfSums += sum;
                firstColumns += first;
                lastColumns += last;
                sum += Vector128.WidenLower(first + last) + Vector128.WidenUpper(first + last);
            }

            // A byte counts once for itself and once for every byte after it.
            var length = (uint)run.Length * 16;
            var total = high + ((ulong)low * length) + (16ul * Vector128.Sum(sumOfSums));

            for (var i = 0; i < 8; i++)
            {
                total += (firstColumns[i] * (ulong)(16 - i)) + (lastColumns[i] * (ulong)(8 - i));
            }

            high = (uint)(total % Prime);
            low = (low + Vector128.Sum(sum)) % Prime;
            data = data[(int)length..];
        }

        foreach (var value in data)
        {
            low += value;
            high += low;
        }

        return ((high % Prime) << 16) | (low % Prime);
    }

    /// <summary>The checksum of two pieces put together, each taken from <see cref="Seed"/>.</summary>
    public static uint Combine(uint first, uint second, long secondLength)
    {
        ulong low = first & 0xFFFF;
        var high = (first >> 16) + (second >> 16) + ((ulong)(secondLength % Prime) * (low + Prime - 1));
        return ((uint)(high % Prime) << 16) | (uint)((low + (second & 0xFFFF) + Prime - 1) % Prime);
    }
}
