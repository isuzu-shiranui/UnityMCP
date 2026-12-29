using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace IsuzuUnityCli.Imaging;

/// <summary>What differs between two images of one size. Alpha is ignored.</summary>
/// <remarks>Rows count up from the bottom, as they do in Unity.</remarks>
public sealed unsafe class PictureDifference
{
    /// <summary>Below this many pixels, starting threads takes longer than they save.</summary>
    private const int ThreadedPixels = 1 << 18;

    private readonly int _threshold;
    private readonly int _grid;
    private readonly int[] _columns;

    public long Changed { get; private set; }

    public long SumDelta { get; private set; }

    public int MaxDelta { get; private set; }

    public int MinX { get; private set; } = int.MaxValue;

    public int MinY { get; private set; } = int.MaxValue;

    public int MaxX { get; private set; } = -1;

    public int MaxY { get; private set; } = -1;

    /// <summary>Changed pixels per grid cell, rows from the bottom.</summary>
    public int[] Cells { get; }

    private PictureDifference(int width, int threshold, int grid)
    {
        _threshold = threshold;
        _grid = grid;
        Cells = new int[grid * grid];

        // A pixel is in cell x * grid / width, so a cell starts at the first pixel for which that holds.
        _columns = new int[grid + 1];

        for (var i = 0; i <= grid; i++)
        {
            _columns[i] = ((i * width) + grid - 1) / grid;
        }
    }

    /// <param name="a">One image.</param>
    /// <param name="b">The other, of the same size.</param>
    /// <param name="threshold">Largest difference in one channel at which a pixel still counts as unchanged.</param>
    /// <param name="grid">Edge of the grid the changed pixels are counted over.</param>
    /// <returns>Null when either image is damaged.</returns>
    public static PictureDifference? Between(Png a, Png b, int threshold, int grid)
    {
        var found = new PictureDifference(a.Width, threshold, grid);
        var threaded = Environment.ProcessorCount > 2 && a.Width * a.Height >= ThreadedPixels;
        using var rowsA = new PngRows(a, threaded);
        using var rowsB = new PngRows(b, threaded);

        // Room for whole vectors past the end of a row.
        var pixels = GC.AllocateUninitializedArray<uint>((a.Width + 4) * 2, pinned: true);
        var pixelsA = (uint*)Unsafe.AsPointer(ref pixels[0]);
        var pixelsB = pixelsA + a.Width + 4;
        var bytes = a.Width * a.BytesPerPixel;
        var skipEqual = threshold >= 0 && a.BytesPerPixel == b.BytesPerPixel;
        var done = 0;

        while (done < a.Height)
        {
            // Bands of RGB and RGBA hold different numbers of rows, so each side moves on when it runs out.
            if (!found.Advance(rowsA, ref found._bandA) || !found.Advance(rowsB, ref found._bandB))
            {
                return null;
            }

            var rows = Math.Min(found._bandA.Rows, found._bandB.Rows);

            for (var i = 0; i < rows; i++, done++)
            {
                var rowA = found._bandA.Take(rowsA.Pitch);
                var rowB = found._bandB.Take(rowsB.Pitch);

                if (skipEqual && new ReadOnlySpan<byte>(rowA, bytes).SequenceEqual(new ReadOnlySpan<byte>(rowB, bytes)))
                {
                    continue;
                }

                Expand(rowA, pixelsA, a.Width, a.BytesPerPixel);
                Expand(rowB, pixelsB, a.Width, b.BytesPerPixel);
                found.AddRow(pixelsA, pixelsB, a.Height - 1 - done, a.Height);
            }
        }

        return found;
    }

    private struct Band
    {
        public byte* Row;
        public int Rows;

        public byte* Take(int pitch)
        {
            var row = Row;
            Row += pitch;
            Rows--;
            return row;
        }
    }

    private Band _bandA;
    private Band _bandB;

    private bool Advance(PngRows from, ref Band band)
    {
        if (band.Rows == 0)
        {
            band.Row = from.Next(out band.Rows);
        }

        return band.Rows > 0;
    }

    /// <summary>Gives every pixel four bytes. The fourth is not cleared.</summary>
    private static void Expand(byte* from, uint* to, int width, int bytesPerPixel)
    {
        if (bytesPerPixel == 4)
        {
            Unsafe.CopyBlockUnaligned(to, from, (uint)width * 4);
            return;
        }

        for (var x = 0; x < width; x += 4)
        {
            var pixels = Vector128.Shuffle(
                Vector128.Load(from + (x * 3)),
                Vector128.Create((byte)0, 1, 2, 16, 3, 4, 5, 16, 6, 7, 8, 16, 9, 10, 11, 16));
            Vector128.Store(pixels.AsUInt32(), to + x);
        }
    }

    private void AddRow(uint* a, uint* b, int y, int height)
    {
        var cells = y * _grid / height * _grid;
        int first = int.MaxValue, last = -1;
        var most = Vector128<int>.Zero;
        var limit = Vector128.Create(_threshold);

        for (var cell = 0; cell < _grid; cell++)
        {
            var changed = Vector128<int>.Zero;
            var sum = Vector128<int>.Zero;
            var end = _columns[cell + 1];

            for (var x = _columns[cell]; x < end; x += 4)
            {
                var pa = Vector128.Load(a + x).AsByte();
                var pb = Vector128.Load(b + x).AsByte();
                var channels = (Vector128.Max(pa, pb) - Vector128.Min(pa, pb)).AsUInt32();

                // The largest channel ends up in the low byte of each pixel.
                var delta = (Vector128.Max(
                    channels.AsByte(),
                    Vector128.Max((channels >>> 8).AsByte(), (channels >>> 16).AsByte())).AsUInt32()
                    & Vector128.Create(0xFFu)).AsInt32();
                var hit = Vector128.GreaterThan(delta, limit);

                if (end - x < 4)
                {
                    hit &= Vector128.LessThan(Vector128.Create(0, 1, 2, 3), Vector128.Create(end - x));
                }

                var bits = hit.ExtractMostSignificantBits();

                if (bits == 0)
                {
                    continue;
                }

                delta &= hit;
                changed -= hit;
                sum += delta;
                most = Vector128.Max(most, delta);
                first = Math.Min(first, x + BitOperations.TrailingZeroCount(bits));
                last = x + BitOperations.Log2(bits);
            }

            var count = Vector128.Sum(changed);
            Changed += count;
            SumDelta += Vector128.Sum(sum);
            Cells[cells + cell] += count;
        }

        if (last < 0)
        {
            return;
        }

        MinX = Math.Min(MinX, first);
        MaxX = Math.Max(MaxX, last);
        MinY = y;
        MaxY = Math.Max(MaxY, y);
        MaxDelta = Math.Max(MaxDelta, Math.Max(Math.Max(most[0], most[1]), Math.Max(most[2], most[3])));
    }
}
