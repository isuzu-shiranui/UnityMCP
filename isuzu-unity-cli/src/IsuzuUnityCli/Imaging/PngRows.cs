using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace IsuzuUnityCli.Imaging;

/// <summary>Decodes a PNG into bands of rows, from the top, that reuse one small piece of memory.</summary>
/// <remarks>
/// A 4K image is 25 MB, and touching that much fresh memory takes longer than decompressing a simple one. When
/// threaded, one thread decompresses and another takes the filters off, while the caller works on the band before.
/// </remarks>
internal sealed unsafe class PngRows : IDisposable
{
    private const int BandBytes = 1 << 18;
    private const int Slots = 4;

    private readonly Png _image;
    private readonly GCHandle _file;
    private readonly Inflater _inflater;
    private readonly byte* _memory;
    private readonly byte* _above;
    private readonly nint _slotSize;
    private readonly int _bandRows;
    private readonly int[] _rows = new int[Slots];
    private readonly Thread[] _threads = [];
    private readonly SemaphoreSlim _free = new(Slots - 1);
    private readonly SemaphoreSlim _inflated = new(0);
    private readonly SemaphoreSlim _finished = new(0);
    private nint _carried;
    private int _inflatedRows;
    private int _filteredRows;
    private uint _checksum = Adler32.Seed;
    private int _band = -1;
    private volatile bool _stop;

    /// <summary>Bytes from one row to the next.</summary>
    public int Pitch { get; }

    /// <summary>Whether the bands ended early because the data is broken.</summary>
    public bool Damaged { get; private set; }

    public PngRows(Png image, bool threaded)
    {
        _image = image;
        Pitch = 1 + (image.Width * image.BytesPerPixel);
        _bandRows = Math.Clamp(BandBytes / Pitch, 1, image.Height);
        _slotSize = (Inflater.Window + ((nint)_bandRows * Pitch) + Inflater.OutputSlack + 63) & ~63;
        _file = GCHandle.Alloc(image.File, GCHandleType.Pinned);
        _inflater = new Inflater((byte*)_file.AddrOfPinnedObject() + image.DataStart, image.DataLength);
        _memory = (byte*)NativeMemory.AlignedAlloc((nuint)((_slotSize * Slots) + Pitch + 64), 64);
        _above = _memory + (_slotSize * Slots);
        NativeMemory.Clear(_above, (nuint)(Pitch + 64));

        if (threaded)
        {
            _threads = [new Thread(InflateAll), new Thread(FilterAll)];

            foreach (var thread in _threads)
            {
                thread.IsBackground = true;
                thread.Start();
            }
        }
    }

    /// <summary>The next band, which is valid until the next call. No rows are left, or readable, when it is null.</summary>
    /// <param name="rows">How many rows it has.</param>
    /// <returns>The first pixel of its first row.</returns>
    public byte* Next(out int rows)
    {
        if (_band >= 0 && _threads.Length > 0)
        {
            _free.Release();
        }

        _band++;
        rows = 0;

        if ((long)_band * _bandRows >= _image.Height || Damaged)
        {
            return null;
        }

        if (_threads.Length > 0)
        {
            _finished.Wait();
        }
        else if (Inflate(_band))
        {
            Filter(_band);
        }

        rows = _rows[_band % Slots];
        Damaged = rows == 0;
        return Damaged ? null : Slot(_band) + 1;
    }

    private byte* Slot(int band) => _memory + (_slotSize * (band % Slots)) + Inflater.Window;

    private void InflateAll()
    {
        for (var band = 0; ; band++)
        {
            var more = Inflate(band);

            // The end of this band is copied into the next slot, before the filters are taken off here.
            _inflated.Release();

            if (!more || _inflatedRows == _image.Height)
            {
                return;
            }
        }
    }

    private void FilterAll()
    {
        for (var band = 0; ; band++)
        {
            _inflated.Wait();
            var more = _rows[band % Slots] > 0 && Filter(band);
            _finished.Release();

            if (!more || _filteredRows == _image.Height)
            {
                return;
            }
        }
    }

    private bool Inflate(int band)
    {
        var start = Slot(band);
        var done = (long)_inflatedRows * Pitch;
        var rows = Math.Min(_bandRows, _image.Height - _inflatedRows);
        var limit = start + ((nint)rows * Pitch);
        var last = _inflatedRows + rows == _image.Height;

        // The rest of the last piece runs into the band, and one byte more is asked of the last band so that the
        // stream has to end there.
        var end = band == 0 && !_inflater.Start()
            ? null
            : _inflater.Fill(start - (nint)Math.Min(done, Inflater.Window), start + _carried, last ? limit + 1 : limit);

        if (end == null || (last && (end != limit || !_inflater.Finished)) || end < limit)
        {
            _rows[band % Slots] = 0;
            return false;
        }

        if (!last)
        {
            if (_threads.Length > 0)
            {
                _free.Wait();
            }

            if (_stop)
            {
                _rows[band % Slots] = 0;
                return false;
            }

            _carried = (nint)(end - limit);
            Unsafe.CopyBlockUnaligned(
                Slot(band + 1) - Inflater.Window, limit - Inflater.Window, (uint)(Inflater.Window + _carried));
        }

        _inflatedRows += rows;
        _rows[band % Slots] = rows;
        return true;
    }

    private bool Filter(int band)
    {
        var rows = _rows[band % Slots];
        var start = Slot(band);
        var stride = Pitch - 1;
        _checksum = Adler32.Add(_checksum, new ReadOnlySpan<byte>(start, rows * Pitch));
        _filteredRows += rows;
        var whole = _filteredRows < _image.Height || _checksum == _inflater.Checksum;
        var up = _above;

        for (var y = 0; y < rows && whole; y++)
        {
            var row = start + ((nint)y * Pitch);

            if (row[0] == 4 && y + 1 < rows && row[Pitch] == 4)
            {
                RowFilter.PaethPair(row + 1, row + Pitch + 1, up, stride, _image.BytesPerPixel);
                up = row + Pitch + 1;
                y++;
                continue;
            }

            whole = RowFilter.Undo(row[0], row + 1, up, stride, _image.BytesPerPixel);
            up = row + 1;
        }

        if (!whole)
        {
            _rows[band % Slots] = 0;
            return false;
        }

        Unsafe.CopyBlockUnaligned(_above, up, (uint)stride);
        return true;
    }

    public void Dispose()
    {
        _stop = true;

        if (_threads.Length > 0)
        {
            _free.Release(Slots);

            foreach (var thread in _threads)
            {
                thread.Join();
            }
        }

        NativeMemory.AlignedFree(_memory);
        _file.Free();
    }
}
