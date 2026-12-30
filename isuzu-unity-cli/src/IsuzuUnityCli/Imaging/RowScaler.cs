using System.Runtime.Intrinsics;

namespace IsuzuUnityCli.Imaging;

/// <summary>
/// Scales part of an image into a larger one as its rows arrive. Averages when the part shrinks and repeats
/// pixels when it grows.
/// </summary>
internal static unsafe class RowScaler
{
    /// <summary>As many rows as fit into 16-bit column sums.</summary>
    private const int NarrowRows = 256;

    /// <param name="image">The image to read.</param>
    /// <param name="threaded">Whether to decode on threads of its own.</param>
    /// <param name="left">First column of the part.</param>
    /// <param name="bottom">First row of the part, counted from the bottom.</param>
    /// <param name="width">Columns in the part.</param>
    /// <param name="height">Rows in the part.</param>
    /// <param name="to">The image to write to.</param>
    /// <param name="toLeft">Its first column.</param>
    /// <param name="toTop">Its first row, from the top.</param>
    /// <param name="toWidth">Columns to fill.</param>
    /// <param name="toHeight">Rows to fill.</param>
    /// <returns>False when the image is damaged.</returns>
    public static bool Scale(
        Png image, bool threaded, int left, int bottom, int width, int height,
        Picture to, int toLeft, int toTop, int toWidth, int toHeight)
    {
        using var source = new PngRows(image, threaded);
        var bytesPerPixel = image.BytesPerPixel;
        var bytes = width * bytesPerPixel;
        var narrow = new ushort[bytes + 16];
        var wide = new uint[bytes];
        var starts = new int[toWidth + 1];

        for (var x = 0; x <= toWidth; x++)
        {
            starts[x] = (int)((long)x * width / toWidth) * bytesPerPixel;
        }

        // Rows arrive from the top, while both are divided counting from the bottom, as Unity does.
        var y = image.Height;
        var row = toHeight - 1;
        var from = (int)((long)row * height / toHeight);
        var held = 0;
        var added = 0;

        for (var band = source.Next(out var rows); band != null; band = source.Next(out rows))
        {
            for (; rows > 0; rows--, band += source.Pitch)
            {
                var inPart = --y - bottom;

                // The rest is still decoded, because damage anywhere has to be noticed.
                if (inPart < 0 || inPart >= height)
                {
                    continue;
                }

                Add(band + (left * bytesPerPixel), narrow, bytes);
                added++;

                if (++held == NarrowRows || inPart == from)
                {
                    Widen(narrow, wide);
                    held = 0;
                }

                if (inPart != from)
                {
                    continue;
                }

                var written = Row(to, toLeft, toTop + toHeight - 1 - row, toWidth);
                Average(wide, starts, bytesPerPixel, added, written);
                Array.Clear(wide);
                added = 0;

                // When the part grows, the rows below it on the sheet show the same source row.
                for (row--; row >= 0; row--)
                {
                    from = (int)((long)row * height / toHeight);

                    if (from != inPart)
                    {
                        break;
                    }

                    written.CopyTo(Row(to, toLeft, toTop + toHeight - 1 - row, toWidth));
                }
            }
        }

        return !source.Damaged;
    }

    private static Span<byte> Row(Picture picture, int left, int y, int width) =>
        picture.Rgb.AsSpan(((y * picture.Width) + left) * 3, width * 3);

    private static void Add(byte* row, ushort[] sums, int count)
    {
        fixed (ushort* to = sums)
        {
            for (var i = 0; i < count; i += 16)
            {
                var bytes = Vector128.Load(row + i);
                Vector128.Store(Vector128.Load(to + i) + Vector128.WidenLower(bytes), to + i);
                Vector128.Store(Vector128.Load(to + i + 8) + Vector128.WidenUpper(bytes), to + i + 8);
            }
        }
    }

    private static void Widen(ushort[] sums, uint[] into)
    {
        for (var i = 0; i < into.Length; i++)
        {
            into[i] += sums[i];
        }

        Array.Clear(sums);
    }

    private static void Average(uint[] sums, int[] starts, int bytesPerPixel, int rows, Span<byte> to)
    {
        for (var x = 0; x < starts.Length - 1; x++)
        {
            var start = starts[x];
            var end = Math.Max(start + bytesPerPixel, starts[x + 1]);
            ulong r = 0, g = 0, b = 0;

            for (var i = start; i < end; i += bytesPerPixel)
            {
                r += sums[i];
                g += sums[i + 1];
                b += sums[i + 2];
            }

            var count = (ulong)((end - start) / bytesPerPixel) * (uint)rows;
            to[x * 3] = (byte)(r / count);
            to[(x * 3) + 1] = (byte)(g / count);
            to[(x * 3) + 2] = (byte)(b / count);
        }
    }
}
