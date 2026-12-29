using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace IsuzuUnityCli.Imaging;

/// <summary>Red, green and blue bytes, rows from the top.</summary>
public sealed record Picture(int Width, int Height, byte[] Rgb);

/// <summary>Reads and writes the plain kind of PNG that Unity writes: 8-bit RGB or RGBA, not interlaced.</summary>
public sealed class Png
{
    /// <summary>Unity's own limit for a texture edge, which also keeps every size below within an int.</summary>
    private const int MaxEdge = 16384;

    /// <summary>What one thread compresses at a time. Smaller pieces lose more matches at their start.</summary>
    private const int PieceBytes = 1 << 19;

    private static readonly uint[][] CrcTables = BuildCrcTables();

    public int Width { get; }

    public int Height { get; }

    internal byte[] File { get; }

    internal int DataStart { get; }

    internal int DataLength { get; }

    internal int BytesPerPixel { get; }

    private Png(byte[] file, int start, int length, int width, int height, int bytesPerPixel)
    {
        File = file;
        DataStart = start;
        DataLength = length;
        BytesPerPixel = bytesPerPixel;
        Width = width;
        Height = height;
    }

    /// <summary>
    /// Reads a file's header and finds its compressed data, which is moved together inside <paramref name="file"/>.
    /// Null when it is any other kind of image.
    /// </summary>
    public static Png? Open(byte[] file)
    {
        ReadOnlySpan<byte> signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

        if (file.Length < 33 || !file.AsSpan().StartsWith(signature)
            || ReadInt(file, 8) != 13 || !file.AsSpan(12, 4).SequenceEqual("IHDR"u8))
        {
            return null;
        }

        var width = ReadInt(file, 16);
        var height = ReadInt(file, 20);

        if (width is < 1 or > MaxEdge || height is < 1 or > MaxEdge
            || file[24] != 8 || file[25] is not (2 or 6) || file[26] != 0 || file[27] != 0 || file[28] != 0)
        {
            return null;
        }

        int start = 0, end = 0;

        for (var at = 33; at + 12 <= file.Length;)
        {
            var size = ReadInt(file, at);

            if (size < 0 || size > file.Length - at - 12)
            {
                return null;
            }

            var type = file.AsSpan(at + 4, 4);

            if (type.SequenceEqual("IDAT"u8))
            {
                if (end == 0)
                {
                    start = end = at + 8;
                }

                Buffer.BlockCopy(file, at + 8, file, end, size);
                end += size;
            }
            else if (type.SequenceEqual("IEND"u8))
            {
                return end > start ? new Png(file, start, end - start, width, height, file[25] == 6 ? 4 : 3) : null;
            }
            else if (!type.SequenceEqual("pHYs"u8) && !type.SequenceEqual("tEXt"u8) && !type.SequenceEqual("zTXt"u8)
                     && !type.SequenceEqual("iTXt"u8) && !type.SequenceEqual("tIME"u8))
            {
                // Transparency by colour, gamma and colour profiles change what the pixels mean.
                return null;
            }

            at += size + 12;
        }

        return null;
    }

    /// <summary>Writes an RGB PNG.</summary>
    /// <remarks>
    /// Pieces are compressed side by side and each goes into a chunk of its own: a flushed deflate stream ends on
    /// a whole byte, so the next one can follow it.
    /// </remarks>
    public static byte[] Write(Picture picture)
    {
        var pitch = 1 + (picture.Width * 3);
        var pieceRows = Math.Max(1, PieceBytes / pitch);
        var pieces = new (MemoryStream Chunk, uint Checksum, int Length)[(picture.Height + pieceRows - 1) / pieceRows];

        Parallel.For(0, pieces.Length, i =>
        {
            var first = i * pieceRows;
            var rows = Math.Min(pieceRows, picture.Height - first);
            var filtered = GC.AllocateUninitializedArray<byte>(rows * pitch);

            for (var y = 0; y < rows; y++)
            {
                FilterUp(picture, first + y, filtered.AsSpan(y * pitch, pitch));
            }

            var data = new MemoryStream(filtered.Length / 8);

            if (i == 0)
            {
                data.Write([0x78, 0x01]);
            }

            var deflate = new DeflateStream(data, CompressionLevel.Fastest, leaveOpen: true);
            deflate.Write(filtered);

            if (i < pieces.Length - 1)
            {
                deflate.Flush();
                var size = data.Length;
                deflate.Dispose();
                data.SetLength(size);
            }
            else
            {
                deflate.Dispose();
            }

            var chunk = new MemoryStream((int)data.Length + 12);
            Chunk(chunk, "IDAT"u8, data.GetBuffer().AsSpan(0, (int)data.Length));
            pieces[i] = (chunk, Adler32.Add(Adler32.Seed, filtered), filtered.Length);
        });

        using var file = new MemoryStream(pieces.Sum(piece => (int)piece.Chunk.Length) + 128);
        file.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);

        Span<byte> header = stackalloc byte[13];
        header.Clear();
        BinaryPrimitives.WriteInt32BigEndian(header, picture.Width);
        BinaryPrimitives.WriteInt32BigEndian(header[4..], picture.Height);
        header[8] = 8;
        header[9] = 2;
        Chunk(file, "IHDR"u8, header);

        var checksum = Adler32.Seed;

        foreach (var piece in pieces)
        {
            file.Write(piece.Chunk.GetBuffer(), 0, (int)piece.Chunk.Length);
            checksum = Adler32.Combine(checksum, piece.Checksum, piece.Length);
        }

        Span<byte> end = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(end, checksum);
        Chunk(file, "IDAT"u8, end);
        Chunk(file, "IEND"u8, []);
        return file.ToArray();
    }

    private static void FilterUp(Picture picture, int y, Span<byte> to)
    {
        var stride = picture.Width * 3;
        var row = picture.Rgb.AsSpan(y * stride, stride);
        to[0] = (byte)(y == 0 ? 0 : 2);
        to = to[1..];

        if (y == 0)
        {
            row.CopyTo(to);
            return;
        }

        var up = picture.Rgb.AsSpan((y - 1) * stride, stride);
        var rows = MemoryMarshal.Cast<byte, Vector128<byte>>(row);
        var ups = MemoryMarshal.Cast<byte, Vector128<byte>>(up);
        var tos = MemoryMarshal.Cast<byte, Vector128<byte>>(to);

        for (var i = 0; i < rows.Length; i++)
        {
            tos[i] = rows[i] - ups[i];
        }

        for (var i = rows.Length * 16; i < stride; i++)
        {
            to[i] = (byte)(row[i] - up[i]);
        }
    }

    private static void Chunk(Stream file, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
        file.Write(number);
        file.Write(type);
        file.Write(data);
        BinaryPrimitives.WriteUInt32BigEndian(number, ~Crc(Crc(0xFFFFFFFF, type), data));
        file.Write(number);
    }

    private static uint Crc(uint crc, ReadOnlySpan<byte> data)
    {
        // Eight bytes at a time, one table for the distance of each from the end.
        for (; data.Length >= 8; data = data[8..])
        {
            var a = BinaryPrimitives.ReadUInt32LittleEndian(data) ^ crc;
            var b = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
            crc = CrcTables[7][a & 0xFF] ^ CrcTables[6][(a >> 8) & 0xFF]
                ^ CrcTables[5][(a >> 16) & 0xFF] ^ CrcTables[4][a >> 24]
                ^ CrcTables[3][b & 0xFF] ^ CrcTables[2][(b >> 8) & 0xFF]
                ^ CrcTables[1][(b >> 16) & 0xFF] ^ CrcTables[0][b >> 24];
        }

        foreach (var value in data)
        {
            crc = (crc >> 8) ^ CrcTables[0][(crc ^ value) & 0xFF];
        }

        return crc;
    }

    private static uint[][] BuildCrcTables()
    {
        var tables = new uint[8][];

        for (var t = 0; t < 8; t++)
        {
            tables[t] = new uint[256];

            for (var i = 0; i < 256; i++)
            {
                if (t > 0)
                {
                    var before = tables[t - 1][i];
                    tables[t][i] = (before >> 8) ^ tables[0][before & 0xFF];
                    continue;
                }

                var value = (uint)i;

                for (var bit = 0; bit < 8; bit++)
                {
                    value = (value & 1) != 0 ? (value >> 1) ^ 0xEDB88320 : value >> 1;
                }

                tables[0][i] = value;
            }
        }

        return tables;
    }

    private static int ReadInt(byte[] file, int at) => BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(at));
}
