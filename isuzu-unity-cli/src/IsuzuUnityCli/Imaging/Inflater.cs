using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace IsuzuUnityCli.Imaging;

/// <summary>Decompresses one zlib stream, a piece at a time.</summary>
/// <remarks>
/// Reads up to <see cref="InputSlack"/> bytes past the input and writes up to <see cref="OutputSlack"/> past the
/// limit it is given, so both have to be there. The checksum is left to the caller, see <see cref="Adler32"/>.
/// </remarks>
internal sealed unsafe class Inflater
{
    public const int Window = 32768;
    public const int InputSlack = 16;
    public const int OutputSlack = 258 + 32;

    private const int LiteralBits = 11;
    private const int DistanceBits = 9;
    private const int MaxCodeBits = 15;

    // An entry holds, from the lowest bit: how many bits it takes with its extra bits (8), the bits of the code
    // alone (7), Special (1) and the value (15). A code too long for the table has Special, the index bits of
    // its second table in the first field, and where that table starts as its value.
    private const uint Literal = 0x80000000;
    private const uint Special = 0x8000;
    private const uint EndOfBlock = Special | 0x4000;
    private const uint Invalid = Special | 0x2000;
    private const uint CodeField = 0x7F00;

    private static readonly uint[] LiteralEntries = BuildLiteralEntries();
    private static readonly uint[] DistanceEntries = BuildDistanceEntries();

    private readonly byte* _end;
    private readonly uint[] _literals = new uint[(1 << LiteralBits) + (288 << (MaxCodeBits - LiteralBits))];
    private readonly uint[] _distances = new uint[(1 << DistanceBits) + (32 << (MaxCodeBits - DistanceBits))];
    private byte* _in;
    private ulong _buffer;
    private int _bits;
    private int _stored = -1;
    private bool _inBlock;
    private bool _lastBlock;

    /// <summary>The first multiple of each short distance that is at least 16, so that no copy has to divide.</summary>
    private static ReadOnlySpan<byte> Periods => [0, 16, 16, 18, 16, 20, 18, 21, 16, 18, 20, 22, 24, 26, 28, 30];

    private static ReadOnlySpan<byte> LengthOrder => [16, 17, 18, 0, 8, 7, 9, 6, 10, 5, 11, 4, 12, 3, 13, 2, 14, 1, 15];

    /// <summary>The checksum the stream ends with, once <see cref="Finished"/>.</summary>
    public uint Checksum { get; private set; }

    public bool Finished { get; private set; }

    public Inflater(byte* input, int length)
    {
        _in = input;
        _end = input + length;
    }

    /// <summary>Reads the two bytes a zlib stream starts with, and answers whether they are right.</summary>
    public bool Start()
    {
        if (_end - _in < 6 || (_in[0] & 15) != 8 || _in[0] >> 4 > 7
            || ((_in[0] << 8) | _in[1]) % 31 != 0 || (_in[1] & 32) != 0)
        {
            return false;
        }

        _in += 2;
        return true;
    }

    /// <summary>
    /// Writes from <paramref name="output"/> until <paramref name="limit"/> is reached or the stream ends. Up to
    /// 257 bytes more may come out, which belong to the next piece.
    /// </summary>
    /// <param name="history">The oldest byte before <paramref name="output"/> that a match may refer to.</param>
    /// <param name="output">Where to write.</param>
    /// <param name="limit">Where to stop.</param>
    /// <returns>Where the output ends, or null when the data is damaged.</returns>
    public byte* Fill(byte* history, byte* output, byte* limit)
    {
        while (output < limit && !Finished)
        {
            if (!_inBlock)
            {
                if (_lastBlock)
                {
                    return Finish() ? output : null;
                }

                if (!StartBlock())
                {
                    return null;
                }
            }

            output = _stored >= 0 ? CopyStored(output, limit) : Decode(history, output, limit);

            if (output == null)
            {
                return null;
            }
        }

        return output;
    }

    private bool Finish()
    {
        var at = _in - (_bits >> 3);

        if (_end - at != 4)
        {
            return false;
        }

        Checksum = ((uint)at[0] << 24) | ((uint)at[1] << 16) | ((uint)at[2] << 8) | at[3];
        Finished = true;
        return true;
    }

    private bool Refill()
    {
        if (_in > _end + (InputSlack - 8))
        {
            return false;
        }

        _buffer |= Unsafe.ReadUnaligned<ulong>(_in) << _bits;
        _in += (63 - _bits) >> 3;
        _bits |= 56;
        return true;
    }

    private uint Take(int count)
    {
        var value = (uint)_buffer & ((1u << count) - 1);
        _buffer >>= count;
        _bits -= count;
        return value;
    }

    private bool StartBlock()
    {
        if (!Refill())
        {
            return false;
        }

        _lastBlock = Take(1) != 0;
        _inBlock = true;

        return Take(2) switch
        {
            0 => StartStored(),
            1 => FixedTables(),
            2 => ReadTables(),
            _ => false,
        };
    }

    private bool StartStored()
    {
        _in -= _bits >> 3;
        _bits = 0;
        _buffer = 0;

        if (_end - _in < 4 || Unsafe.ReadUnaligned<ushort>(_in) != (ushort)~Unsafe.ReadUnaligned<ushort>(_in + 2))
        {
            return false;
        }

        _stored = Unsafe.ReadUnaligned<ushort>(_in);
        _in += 4;
        return _stored <= _end - _in;
    }

    private bool FixedTables()
    {
        Span<byte> lengths = stackalloc byte[288 + 32];
        lengths[..144].Fill(8);
        lengths[144..256].Fill(9);
        lengths[256..280].Fill(7);
        lengths[280..288].Fill(8);
        lengths[288..].Fill(5);

        return Build(lengths[..288], LiteralEntries, _literals, LiteralBits)
            && Build(lengths[288..], DistanceEntries, _distances, DistanceBits);
    }

    private bool ReadTables()
    {
        var literals = (int)Take(5) + 257;
        var distances = (int)Take(5) + 1;
        var codes = (int)Take(4) + 4;

        if (literals > 286 || distances > 30)
        {
            return false;
        }

        Span<byte> codeLengths = stackalloc byte[19];
        codeLengths.Clear();

        for (var i = 0; i < codes; i++)
        {
            if (_bits < 3 && !Refill())
            {
                return false;
            }

            codeLengths[LengthOrder[i]] = (byte)Take(3);
        }

        Span<uint> symbols = stackalloc uint[19];

        for (var i = 0; i < symbols.Length; i++)
        {
            symbols[i] = (uint)i << 16;
        }

        Span<uint> table = stackalloc uint[128];

        if (!Build(codeLengths, symbols, table, 7))
        {
            return false;
        }

        Span<byte> lengths = stackalloc byte[286 + 30];
        lengths.Clear();

        for (var i = 0; i < literals + distances;)
        {
            if (!Refill())
            {
                return false;
            }

            var entry = table[(int)(_buffer & 127)];

            if ((entry & Special) != 0)
            {
                return false;
            }

            Take((int)(entry & 0xFF));
            var symbol = entry >> 16;

            if (symbol < 16)
            {
                lengths[i++] = (byte)symbol;
                continue;
            }

            if (symbol == 16 && i == 0)
            {
                return false;
            }

            var value = symbol == 16 ? lengths[i - 1] : (byte)0;
            var repeat = (int)(symbol == 16 ? 3 + Take(2) : symbol == 17 ? 3 + Take(3) : 11 + Take(7));

            if (repeat > literals + distances - i)
            {
                return false;
            }

            lengths.Slice(i, repeat).Fill(value);
            i += repeat;
        }

        return lengths[256] != 0
            && Build(lengths[..literals], LiteralEntries, _literals, LiteralBits)
            && Build(lengths.Slice(literals, distances), DistanceEntries, _distances, DistanceBits);
    }

    /// <summary>Lays out the lookup table of one code, with second tables for codes longer than its index.</summary>
    private static bool Build(ReadOnlySpan<byte> lengths, ReadOnlySpan<uint> values, Span<uint> table, int tableBits)
    {
        Span<int> count = stackalloc int[MaxCodeBits + 1];
        count.Clear();

        foreach (var length in lengths)
        {
            count[length]++;
        }

        Span<int> next = stackalloc int[MaxCodeBits + 2];
        next[1] = 0;
        int left = 1, used = 0, longest = 0;

        for (var length = 1; length <= MaxCodeBits; length++)
        {
            left = (left << 1) - count[length];

            if (left < 0)
            {
                return false;
            }

            next[length + 1] = (next[length] + count[length]) << 1;
            used += count[length];
            longest = count[length] > 0 ? length : longest;
        }

        // Only a code with a single one-bit symbol, or with none, may leave patterns without a meaning.
        if (left > 0 && (used > 1 || longest > 1))
        {
            return false;
        }

        var size = 1 << tableBits;
        table[..size].Fill(Invalid);
        var free = size;
        var secondBits = Math.Max(0, longest - tableBits);

        for (var symbol = 0; symbol < lengths.Length; symbol++)
        {
            int length = lengths[symbol];

            if (length == 0)
            {
                continue;
            }

            var code = Reverse(next[length]++, length);

            if (length <= tableBits)
            {
                Spread(table[..size], code, length, values[symbol]);
                continue;
            }

            ref var first = ref table[code & (size - 1)];

            if (first == Invalid)
            {
                first = ((uint)free << 16) | Special | (uint)secondBits;
                table.Slice(free, 1 << secondBits).Fill(Invalid);
                free += 1 << secondBits;
            }

            Spread(
                table.Slice((int)(first >> 16), 1 << secondBits), code >> tableBits, length - tableBits, values[symbol]);
        }

        return true;
    }

    private static void Spread(Span<uint> table, int code, int length, uint value)
    {
        value += ((uint)length << 8) | (uint)length;

        for (var i = code; i < table.Length; i += 1 << length)
        {
            table[i] = value;
        }
    }

    private static int Reverse(int code, int length)
    {
        var reversed = 0;

        for (; length > 0; length--, code >>= 1)
        {
            reversed = (reversed << 1) | (code & 1);
        }

        return reversed;
    }

    private byte* CopyStored(byte* output, byte* limit)
    {
        var size = (int)Math.Min(_stored, limit - output);
        Unsafe.CopyBlockUnaligned(output, _in, (uint)size);
        _in += size;
        _stored -= size;

        if (_stored == 0)
        {
            _stored = -1;
            _inBlock = false;
        }

        return output + size;
    }

    private byte* Decode(byte* history, byte* output, byte* limit)
    {
        // Fields would be written back on every step, so the loop works on locals.
        var input = _in;
        var inputLimit = _end + (InputSlack - 8);
        var buffer = _buffer;
        var bits = _bits;

        fixed (uint* literals = _literals, distances = _distances)
        {
            if (input > inputLimit)
            {
                return null;
            }

            buffer |= Unsafe.ReadUnaligned<ulong>(input) << bits;
            input += (63 - bits) >> 3;
            bits |= 56;
            var entry = literals[buffer & ((1 << LiteralBits) - 1)];

            while (output < limit)
            {
                if (input > inputLimit)
                {
                    return null;
                }

                buffer |= Unsafe.ReadUnaligned<ulong>(input) << bits;
                input += (63 - bits) >> 3;
                bits |= 56;

                // The entry was looked up before the refill, which only adds bits above the ones that chose it, so
                // the lookup does not wait for the refill. At least 20 bits are left at every such point.
                //
                // Three literals from the first table take at most 33 of the 56 bits. A shift only looks at the
                // low six bits of its count, so an entry can be used as one without masking.
                if ((int)entry < 0)
                {
                    buffer >>= (int)entry;
                    bits -= (byte)entry;
                    *output++ = (byte)(entry >> 16);
                    entry = literals[buffer & ((1 << LiteralBits) - 1)];

                    if ((int)entry < 0)
                    {
                        buffer >>= (int)entry;
                        bits -= (byte)entry;
                        *output++ = (byte)(entry >> 16);
                        entry = literals[buffer & ((1 << LiteralBits) - 1)];

                        if ((int)entry < 0)
                        {
                            buffer >>= (int)entry;
                            bits -= (byte)entry;
                            *output++ = (byte)(entry >> 16);
                            entry = literals[buffer & ((1 << LiteralBits) - 1)];
                            continue;
                        }
                    }
                }

                if ((entry & Special) != 0)
                {
                    if ((entry & CodeField) == 0)
                    {
                        buffer >>= LiteralBits;
                        bits -= LiteralBits;
                        entry = literals[(entry >> 16) + (buffer & ((1u << (int)entry) - 1))];

                        if ((int)entry < 0)
                        {
                            buffer >>= (int)entry;
                            bits -= (byte)entry;
                            *output++ = (byte)(entry >> 16);
                            entry = literals[buffer & ((1 << LiteralBits) - 1)];
                            continue;
                        }
                    }

                    if ((entry & Special) != 0)
                    {
                        if ((entry & Invalid) == Invalid)
                        {
                            return null;
                        }

                        buffer >>= (int)entry;
                        bits -= (byte)entry;
                        _inBlock = false;
                        break;
                    }
                }

                var length = (int)((entry >> 16) + ((buffer & ((1ul << (int)entry) - 1)) >> (int)(entry >> 8)));
                buffer >>= (int)entry;
                bits -= (byte)entry;

                // Before the refill for the same reason. At most two literals came first, so 14 bits are left.
                entry = distances[buffer & ((1 << DistanceBits) - 1)];

                if (input > inputLimit)
                {
                    return null;
                }

                buffer |= Unsafe.ReadUnaligned<ulong>(input) << bits;
                input += (63 - bits) >> 3;
                bits |= 56;

                if ((entry & Special) != 0)
                {
                    if ((entry & CodeField) != 0)
                    {
                        return null;
                    }

                    buffer >>= DistanceBits;
                    bits -= DistanceBits;
                    entry = distances[(entry >> 16) + (buffer & ((1u << (int)entry) - 1))];

                    if ((entry & Special) != 0)
                    {
                        return null;
                    }
                }

                var distance = (long)((entry >> 16) + ((buffer & ((1ul << (int)entry) - 1)) >> (int)(entry >> 8)));
                buffer >>= (int)entry;
                bits -= (byte)entry;

                if (distance > output - history)
                {
                    return null;
                }

                Copy(output, distance, length);
                output += length;
                entry = literals[buffer & ((1 << LiteralBits) - 1)];
            }
        }

        _in = input;
        _buffer = buffer;
        _bits = bits;
        return output;
    }

    /// <summary>Repeats what lies <paramref name="distance"/> back, in steps of 16 bytes that may overrun the end.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Copy(byte* output, long distance, int length)
    {
        var end = output + length;

        if (distance == 1)
        {
            var value = Vector128.Create(output[-1]);

            do
            {
                Vector128.Store(value, output);
                output += 16;
            }
            while (output < end);

            return;
        }

        if (distance < 16)
        {
            // A step may not read what it is about to write, so go back whole repeats until it does not.
            var period = (long)Periods[(int)distance];
            var head = output + Math.Min(period - distance, length);

            for (; output < head; output++)
            {
                *output = output[-distance];
            }

            distance = period;
        }

        for (; output < end; output += 16)
        {
            Vector128.Store(Vector128.Load(output - distance), output);
        }
    }

    private static uint[] BuildLiteralEntries()
    {
        var entries = new uint[288];
        Array.Fill(entries, Invalid);

        for (var i = 0; i < 256; i++)
        {
            entries[i] = Literal | ((uint)i << 16);
        }

        entries[256] = EndOfBlock;
        var length = 3u;

        for (var i = 0; i < 28; i++)
        {
            var extra = i < 8 ? 0 : (i >> 2) - 1;
            entries[257 + i] = (length << 16) | (uint)extra;
            length += 1u << extra;
        }

        entries[285] = 258u << 16;
        return entries;
    }

    private static uint[] BuildDistanceEntries()
    {
        var entries = new uint[32];
        Array.Fill(entries, Invalid);
        var distance = 1u;

        for (var i = 0; i < 30; i++)
        {
            var extra = i < 4 ? 0 : (i >> 1) - 1;
            entries[i] = (distance << 16) | (uint)extra;
            distance += 1u << extra;
        }

        return entries;
    }
}
