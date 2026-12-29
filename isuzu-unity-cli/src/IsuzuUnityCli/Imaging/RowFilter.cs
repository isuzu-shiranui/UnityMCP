using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace IsuzuUnityCli.Imaging;

/// <summary>Takes the PNG row filters back off, in place.</summary>
/// <remarks>May read up to 15 bytes past either row, and writes nothing past the end.</remarks>
internal static unsafe class RowFilter
{
    /// <param name="filter">The byte the row starts with in the file.</param>
    /// <param name="row">The row after that byte.</param>
    /// <param name="up">The finished row above.</param>
    /// <param name="stride">Bytes in a row.</param>
    /// <param name="bytesPerPixel">3 or 4.</param>
    /// <returns>Whether the filter is one that exists.</returns>
    public static bool Undo(int filter, byte* row, byte* up, int stride, int bytesPerPixel)
    {
        switch (filter)
        {
            case 0:
                return true;

            case 1:
                Sub(row, stride, bytesPerPixel);
                return true;

            case 2:
                Up(row, up, stride);
                return true;

            case 3:
                Average(row, up, stride, bytesPerPixel);
                return true;

            case 4:
                Paeth(row, up, stride, bytesPerPixel);
                return true;

            default:
                return false;
        }
    }

    private static void Up(byte* row, byte* up, int stride)
    {
        var i = 0;

        for (; i <= stride - 64; i += 64)
        {
            Vector128.Store(Vector128.Load(row + i) + Vector128.Load(up + i), row + i);
            Vector128.Store(Vector128.Load(row + i + 16) + Vector128.Load(up + i + 16), row + i + 16);
            Vector128.Store(Vector128.Load(row + i + 32) + Vector128.Load(up + i + 32), row + i + 32);
            Vector128.Store(Vector128.Load(row + i + 48) + Vector128.Load(up + i + 48), row + i + 48);
        }

        for (; i <= stride - 16; i += 16)
        {
            Vector128.Store(Vector128.Load(row + i) + Vector128.Load(up + i), row + i);
        }

        for (; i < stride; i++)
        {
            row[i] += up[i];
        }
    }

    /// <summary>Each pixel adds to the one before, so four are summed within a vector and carried to the next.</summary>
    private static void Sub(byte* row, int stride, int bytesPerPixel)
    {
        var i = 0;

        if (bytesPerPixel == 4)
        {
            var carry = Vector128<byte>.Zero;

            for (; i <= stride - 16; i += 16)
            {
                var x = Vector128.Load(row + i);
                x += Vector128.Shuffle(x, Vector128.Create((byte)16, 16, 16, 16, 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11));
                x += Vector128.Shuffle(x, Vector128.Create((byte)16, 16, 16, 16, 16, 16, 16, 16, 0, 1, 2, 3, 4, 5, 6, 7));
                x += carry;
                Vector128.Store(x, row + i);
                carry = Vector128.Shuffle(x, Vector128.Create((byte)12, 13, 14, 15, 12, 13, 14, 15, 12, 13, 14, 15, 12, 13, 14, 15));
            }
        }
        else
        {
            var carry = Vector128<byte>.Zero;

            for (; i <= stride - 12; i += 12)
            {
                var x = Vector128.Load(row + i);
                x += Vector128.Shuffle(x, Vector128.Create((byte)16, 16, 16, 0, 1, 2, 3, 4, 5, 6, 7, 8, 16, 16, 16, 16));
                x += Vector128.Shuffle(x, Vector128.Create((byte)16, 16, 16, 16, 16, 16, 0, 1, 2, 3, 4, 5, 16, 16, 16, 16));
                x += carry;
                Unsafe.WriteUnaligned(row + i, x.AsUInt64().ToScalar());
                Unsafe.WriteUnaligned(row + i + 8, x.AsUInt32().GetElement(2));
                carry = Vector128.Shuffle(x, Vector128.Create((byte)9, 10, 11, 9, 10, 11, 9, 10, 11, 9, 10, 11, 16, 16, 16, 16));
            }
        }

        for (i = Math.Max(i, bytesPerPixel); i < stride; i++)
        {
            row[i] += row[i - bytesPerPixel];
        }
    }

    private static void Average(byte* row, byte* up, int stride, int bytesPerPixel)
    {
        var left = 0u;

        for (var i = 0; i < stride; i += bytesPerPixel)
        {
            // Four bytes at once in one register: halves without the bit each would lend its neighbour, then a
            // sum whose top bits are added apart so that nothing carries over.
            var over = Unsafe.ReadUnaligned<uint>(up + i);
            var half = (left & over) + (((left ^ over) & 0xFEFEFEFE) >> 1);
            var x = Unsafe.ReadUnaligned<uint>(row + i);
            left = ((x & 0x7F7F7F7F) + (half & 0x7F7F7F7F)) ^ ((x ^ half) & 0x80808080);
            WritePixel(row + i, left, bytesPerPixel);
        }
    }

    private static void Paeth(byte* row, byte* up, int stride, int bytesPerPixel)
    {
        var left = Vector128<short>.Zero;
        var corner = Vector128<short>.Zero;

        for (var i = 0; i < stride; i += bytesPerPixel)
        {
            var over = Widen(up + i);
            left = Add(Widen(row + i), Predict(left, over, corner));
            corner = over;
            WritePixel(row + i, Narrow(left), bytesPerPixel);
        }
    }

    /// <summary>Two rows that both use the last filter, the lower one a pixel behind the upper.</summary>
    /// <remarks>
    /// Every pixel waits for the one to its left, which leaves most of a core idle. The lower row fills that time.
    /// </remarks>
    public static void PaethPair(byte* row, byte* below, byte* up, int stride, int bytesPerPixel)
    {
        var corner = Vector128<short>.Zero;
        var left = Vector128<short>.Zero;
        var belowCorner = Vector128<short>.Zero;
        var belowLeft = Vector128<short>.Zero;

        for (var i = 0; i < stride; i += bytesPerPixel)
        {
            var over = Widen(up + i);
            var pixel = Add(Widen(row + i), Predict(left, over, corner));
            corner = over;
            WritePixel(row + i, Narrow(pixel), bytesPerPixel);

            if (i > 0)
            {
                belowLeft = Add(Widen(below + i - bytesPerPixel), Predict(belowLeft, left, belowCorner));
                belowCorner = left;
                WritePixel(below + i - bytesPerPixel, Narrow(belowLeft), bytesPerPixel);
            }

            left = pixel;
        }

        var last = below + stride - bytesPerPixel;
        WritePixel(last, Narrow(Add(Widen(last), Predict(belowLeft, left, belowCorner))), bytesPerPixel);
    }

    /// <summary>
    /// Whichever of the three is closest to left + over - corner, in the form with the fewest steps that wait for
    /// <paramref name="left"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<short> Predict(Vector128<short> left, Vector128<short> over, Vector128<short> corner)
    {
        var low = Vector128.Min(left, over);
        var high = Vector128.Max(left, over);
        var middle = corner + corner + corner - over - left;
        var inner = Vector128.ConditionalSelect(Vector128.GreaterThan(high, middle), corner, low);
        return Vector128.ConditionalSelect(Vector128.GreaterThan(middle, low), inner, high);
    }

    /// <summary>Adds as bytes. The upper half of every lane is zero on both sides and stays so.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<short> Add(Vector128<short> a, Vector128<short> b) => (a.AsByte() + b.AsByte()).AsInt16();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint Narrow(Vector128<short> pixel) =>
        Vector128.Shuffle(pixel.AsByte(), Vector128.Create((byte)0, 2, 4, 6, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16))
            .AsUInt32().ToScalar();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<short> Widen(byte* pixel) =>
        Vector128.WidenLower(Vector128.CreateScalarUnsafe(Unsafe.ReadUnaligned<uint>(pixel)).AsByte()).AsInt16();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WritePixel(byte* to, uint pixel, int bytesPerPixel)
    {
        if (bytesPerPixel == 4)
        {
            Unsafe.WriteUnaligned(to, pixel);
            return;
        }

        Unsafe.WriteUnaligned(to, (ushort)pixel);
        to[2] = (byte)(pixel >> 16);
    }
}
