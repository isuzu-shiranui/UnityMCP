using System.Buffers.Binary;
using System.IO.Compression;
using IsuzuUnityCli.Imaging;
using Xunit;

namespace IsuzuUnityCli.Tests;

/// <summary>The decoder against the zlib of .NET and a plain, slow reading of the PNG filters.</summary>
public sealed class PngTests
{
    private sealed record Source(int Width, int Height, int BytesPerPixel, byte[] Raw, byte[] File);

    private static Source Make(int width, int height, int bytesPerPixel, int noise, CompressionLevel level, int seed)
    {
        var random = new Random(seed);
        var pitch = 1 + (width * bytesPerPixel);
        var raw = new byte[pitch * height];

        for (var i = 0; i < raw.Length; i++)
        {
            raw[i] = (byte)(i % pitch == 0 ? random.Next(5) : random.Next(100) < noise ? random.Next(256) : i % 7 / 6);
        }

        using var data = new MemoryStream();

        using (var zlib = new ZLibStream(data, level, leaveOpen: true))
        {
            zlib.Write(raw);
        }

        return new Source(width, height, bytesPerPixel, raw, Wrap(width, height, bytesPerPixel, data.ToArray()));
    }

    private static byte[] Wrap(int width, int height, int bytesPerPixel, byte[] data)
    {
        using var file = new MemoryStream();
        file.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        header[8] = 8;
        header[9] = (byte)(bytesPerPixel == 4 ? 6 : 2);
        Chunk("IHDR"u8, header);

        foreach (var piece in data.Chunk(5000))
        {
            Chunk("IDAT"u8, piece);
        }

        Chunk("IEND"u8, []);
        return file.ToArray();

        void Chunk(ReadOnlySpan<byte> type, byte[] content)
        {
            var number = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(number, content.Length);
            file.Write(number);
            file.Write(type);
            file.Write(content);
            file.Write(new byte[4]);
        }
    }

    /// <summary>The pixels as the PNG specification words the filters, one byte at a time.</summary>
    private static byte[] Expected(Source source)
    {
        var stride = source.Width * source.BytesPerPixel;
        var pixels = new byte[stride * source.Height];

        for (var y = 0; y < source.Height; y++)
        {
            var filter = source.Raw[y * (stride + 1)];

            for (var i = 0; i < stride; i++)
            {
                var left = i < source.BytesPerPixel ? 0 : pixels[(y * stride) + i - source.BytesPerPixel];
                var over = y == 0 ? 0 : pixels[((y - 1) * stride) + i];
                var corner = y == 0 || i < source.BytesPerPixel ? 0 : pixels[((y - 1) * stride) + i - source.BytesPerPixel];
                var guess = left + over - corner;
                int toLeft = Math.Abs(guess - left), toOver = Math.Abs(guess - over), toCorner = Math.Abs(guess - corner);
                var add = filter switch
                {
                    1 => left,
                    2 => over,
                    3 => (left + over) / 2,
                    4 => toLeft <= toOver && toLeft <= toCorner ? left : toOver <= toCorner ? over : corner,
                    _ => 0,
                };
                pixels[(y * stride) + i] = (byte)(source.Raw[(y * (stride + 1)) + 1 + i] + add);
            }
        }

        return pixels;
    }

    private static unsafe byte[]? Decode(byte[] file, bool threaded)
    {
        if (Png.Open(file) is not { } image)
        {
            return null;
        }

        using var rows = new PngRows(image, threaded);
        var stride = image.Width * image.BytesPerPixel;
        var pixels = new byte[stride * image.Height];
        var y = 0;

        for (var band = rows.Next(out var count); band != null; band = rows.Next(out count))
        {
            for (var i = 0; i < count; i++, y++)
            {
                new ReadOnlySpan<byte>(band + (i * rows.Pitch), stride).CopyTo(pixels.AsSpan(y * stride));
            }
        }

        return rows.Damaged ? null : pixels;
    }

    [Theory]
    [InlineData(1, 1, 3)]
    [InlineData(1, 40, 4)]
    [InlineData(2, 40, 3)]
    [InlineData(5, 90, 3)]
    [InlineData(17, 33, 4)]
    [InlineData(700, 500, 3)]
    [InlineData(701, 500, 4)]
    [InlineData(16384, 20, 4)]
    public void EveryFilterAndKindOfBlockIsRead(int width, int height, int bytesPerPixel)
    {
        foreach (var level in new[] { CompressionLevel.NoCompression, CompressionLevel.Fastest, CompressionLevel.SmallestSize })
        {
            foreach (var noise in new[] { 0, 3, 50, 100 })
            {
                var source = Make(width, height, bytesPerPixel, noise, level, width + noise);
                var expected = Expected(source);

                Assert.True(expected.AsSpan().SequenceEqual(Decode([.. source.File], threaded: false)), $"{level} {noise}");
                Assert.True(expected.AsSpan().SequenceEqual(Decode([.. source.File], threaded: true)), $"{level} {noise} threaded");
            }
        }
    }

    /// <summary>
    /// The decoder works on bare pointers, so what matters is that nothing outside its buffers is touched. A
    /// damaged file has to come out as the original pixels or not at all.
    /// </summary>
    [Fact]
    public void DamagedDataIsNoticed()
    {
        var random = new Random(5);

        foreach (var noise in new[] { 0, 5, 60 })
        {
            foreach (var level in new[] { CompressionLevel.NoCompression, CompressionLevel.Fastest, CompressionLevel.SmallestSize })
            {
                var source = Make(90, 80, 3, noise, level, noise);
                var expected = Expected(source);

                for (var i = 0; i < 700; i++)
                {
                    byte[] file = [.. source.File];
                    var start = 41 + random.Next(i % 2 == 0 ? 120 : file.Length - 41 - 16);

                    for (var n = random.Next(1, 4); n > 0; n--)
                    {
                        file[Math.Min(file.Length - 17, start + random.Next(8))] = (byte)random.Next(256);
                    }

                    if (Decode(file, threaded: i % 50 == 0) is { } pixels)
                    {
                        Assert.True(expected.AsSpan().SequenceEqual(pixels));
                    }
                }
            }
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(400)]
    public void ACutOrOverlongStreamIsRefused(int removed)
    {
        var source = Make(60, 50, 3, 40, CompressionLevel.Fastest, 1);
        using var data = new MemoryStream();

        using (var zlib = new ZLibStream(data, CompressionLevel.Fastest, leaveOpen: true))
        {
            zlib.Write(source.Raw);
            zlib.Write(removed == 0 ? [1] : []);
        }

        Assert.Null(Decode(Wrap(60, 50, 3, data.ToArray()[..^removed]), threaded: false));
        Assert.Null(Decode(Wrap(60, 50, 3, data.ToArray()[..^removed]), threaded: true));
    }

    /// <summary>More than one piece, so that joining them is covered, read back by the zlib of .NET.</summary>
    [Theory]
    [InlineData(3, 2)]
    [InlineData(900, 700)]
    public void WhatIsWrittenIsAValidPng(int width, int height)
    {
        var picture = new Picture(width, height, new byte[width * height * 3]);
        var random = new Random(9);

        for (var i = 0; i < picture.Rgb.Length; i++)
        {
            picture.Rgb[i] = (byte)((i / 50) + random.Next(4));
        }

        var file = Png.Write(picture);
        Assert.True(picture.Rgb.AsSpan().SequenceEqual(Decode([.. file], threaded: false)));

        using var data = new MemoryStream();

        for (var at = 8; at < file.Length;)
        {
            var size = BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(at));
            Assert.Equal(PlainCrc(file.AsSpan(at + 4, size + 4)), BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(at + 8 + size)));

            if (file.AsSpan(at + 4, 4).SequenceEqual("IDAT"u8))
            {
                data.Write(file, at + 8, size);
            }

            at += size + 12;
        }

        data.Position = 0;
        using var zlib = new ZLibStream(data, CompressionMode.Decompress);
        using var raw = new MemoryStream();
        zlib.CopyTo(raw);
        Assert.Equal(((width * 3) + 1) * height, raw.Length);
    }

    private static uint PlainCrc(ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFF;

        foreach (var value in data)
        {
            crc ^= value;

            for (var bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320 : crc >> 1;
            }
        }

        return ~crc;
    }
}
