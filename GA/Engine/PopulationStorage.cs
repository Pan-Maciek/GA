using System.Runtime.Intrinsics.X86;

namespace GA;

/// <summary>
/// Flat storage for a whole population: <see cref="Size"/> records of <see cref="RecordSize"/> bytes each, individual
/// <c>i</c> at byte <c>i * RecordSize</c>. The storage does not know what is inside a record; the genome view the
/// generator emits reads each gene at a fixed byte offset from the start of its record.
/// </summary>
/// <remarks>
/// The buffer is allocated once on the pinned object heap and its first record is aligned to a 64-byte cache line,
/// so the base pointer stays valid for the lifetime of the storage and records never move.
/// </remarks>
public sealed unsafe class PopulationStorage
{
    private const int CacheLine = 64;

    private readonly byte[] _buffer; // keeps the pinned memory alive; all access goes through _base
    private readonly byte* _base;
    private readonly int _recordSize;
    private readonly GenomeShape? _shape;

    /// <param name="recordSize">Bytes per individual; a multiple of 8 so every record stays 8-byte aligned.</param>
    /// <param name="size">Number of individuals.</param>
    public PopulationStorage(int recordSize, int size) : this(recordSize, size, null)
    {
    }

    private PopulationStorage(int recordSize, int size, GenomeShape? shape)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(recordSize);
        ArgumentOutOfRangeException.ThrowIfNegative(size);
        if (recordSize % 8 != 0)
            throw new ArgumentOutOfRangeException(nameof(recordSize), recordSize, "Must be a multiple of 8.");
        Size = size;
        _recordSize = recordSize;
        _shape = shape;
        if (size == 0 || recordSize == 0)
        {
            _buffer = [];
            _base = null;
            return;
        }
        _buffer = GC.AllocateArray<byte>(checked(recordSize * size + CacheLine - 1), pinned: true);
        byte* raw = (byte*)Unsafe.AsPointer(ref _buffer[0]);
        _base = (byte*)(((nint)raw + (CacheLine - 1)) & ~(nint)(CacheLine - 1));
    }

    /// <summary>Storage for <paramref name="size"/> individuals of <typeparamref name="TGenome"/>.</summary>
    /// <exception cref="InvalidOperationException">The genome has genes sized at run time: pass its shape.</exception>
    public static PopulationStorage For<TGenome>(int size)
        where TGenome : IGenome<TGenome>, allows ref struct
        => For<TGenome>(size, null);

    /// <summary>
    /// Storage for <paramref name="size"/> individuals of <typeparamref name="TGenome"/>, laid out by <paramref name="shape"/>
    /// when the genome has genes sized at run time (it is ignored otherwise, and may be null).
    /// </summary>
    public static PopulationStorage For<TGenome>(int size, GenomeShape? shape)
        where TGenome : IGenome<TGenome>, allows ref struct
    {
        if (!TGenome.IsSized) return new(TGenome.RecordSize, size, null);
        CheckShape<TGenome>(shape);
        return new(shape!.RecordSize, size, shape);
    }

    /// <summary>Throws unless <paramref name="shape"/> is a shape of <typeparamref name="TGenome"/> (when it needs one).</summary>
    internal static void CheckShape<TGenome>(GenomeShape? shape)
        where TGenome : IGenome<TGenome>, allows ref struct
    {
        if (!TGenome.IsSized) return;
        if (shape is null)
            throw new InvalidOperationException($"{typeof(TGenome).Name} has genes sized at run time: it needs a {typeof(TGenome).Name}.Shape, which a [Shape] method of the problem returns.");
        if (shape.GetType() != TGenome.ShapeType)
            throw new ArgumentException($"The shape is a {shape.GetType().FullName}, but {typeof(TGenome).Name} needs a {TGenome.ShapeType?.FullName}.", nameof(shape));
    }

    /// <summary>Number of individuals.</summary>
    public int Size { get; }

    /// <summary>Size in bytes of one individual's record.</summary>
    public int RecordSize => _recordSize;

    /// <summary>The shape the records are laid out by, for genomes with genes sized at run time; null for the others.</summary>
    public GenomeShape? Shape => _shape;

    /// <summary>The first byte of individual <paramref name="i"/>'s record.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ref byte Record(int i)
    {
        if ((uint)i >= (uint)Size) ThrowIndex(i);
        return ref *(_base + (nint)i * _recordSize);
    }

    /// <summary>Bytes between consecutive records of <typeparamref name="TGenome"/>: a JIT-time constant unless the genome is sized at run time.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int Stride<TGenome>()
        where TGenome : IGenome<TGenome>, allows ref struct
        => TGenome.IsSized ? _recordSize : TGenome.RecordSize;

    /// <summary>Validates [<paramref name="start"/>, <paramref name="end"/>) once for <typeparamref name="TGenome"/> and returns the start byte.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ref byte RecordRange<TGenome>(int start, int end)
        where TGenome : IGenome<TGenome>, allows ref struct
    {
        CheckGenome<TGenome>();
        if ((uint)start > (uint)end || (uint)end > (uint)Size) ThrowRange(start, end);
        return ref *(_base + (nint)start * Stride<TGenome>());
    }

    /// <summary>The first byte of individual <paramref name="i"/>'s record, using a JIT-constant stride when fixed-size.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal ref byte Record<TGenome>(int i)
        where TGenome : IGenome<TGenome>, allows ref struct
    {
        if ((uint)i >= (uint)Size) ThrowIndex(i);
        return ref *(_base + (nint)i * Stride<TGenome>());
    }

    /// <summary>
    /// Hints the CPU to start loading individual <paramref name="i"/>'s record (its first 8 cache lines) into cache, so a
    /// read a little later does not stall on memory. Changes nothing observable; does nothing without SSE.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void Prefetch<TGenome>(int i)
        where TGenome : IGenome<TGenome>, allows ref struct
    {
        if (!Sse.IsSupported) return;
        int stride = Stride<TGenome>();
        if (stride == 0) return;
        byte* first = _base + (nint)i * stride;
        if (!TGenome.IsSized)
        {
            // _base is 64-byte aligned: multiples of 64 start on a cache-line boundary, and divisors of 64 never cross one.
            if ((stride & (CacheLine - 1)) == 0)
            {
                int lines = Math.Min(stride / CacheLine, 8);
                if (lines >= 1) Sse.Prefetch0(first);
                if (lines >= 2) Sse.Prefetch0(first + 1 * CacheLine);
                if (lines >= 3) Sse.Prefetch0(first + 2 * CacheLine);
                if (lines >= 4) Sse.Prefetch0(first + 3 * CacheLine);
                if (lines >= 5) Sse.Prefetch0(first + 4 * CacheLine);
                if (lines >= 6) Sse.Prefetch0(first + 5 * CacheLine);
                if (lines >= 7) Sse.Prefetch0(first + 6 * CacheLine);
                if (lines >= 8) Sse.Prefetch0(first + 7 * CacheLine);
                return;
            }
            if (stride < CacheLine && (CacheLine % stride) == 0)
            {
                Sse.Prefetch0(first);
                return;
            }
        }
        nint line = (nint)first & ~(nint)(CacheLine - 1), last = Math.Min((nint)(first + stride - 1), line + 7 * CacheLine);
        for (; line <= last; line += CacheLine) Sse.Prefetch0((void*)line);
    }

    /// <summary>All bytes of individual <paramref name="i"/>'s record.</summary>
    public Span<byte> RecordBytes(int i) => new(Unsafe.AsPointer(ref Record(i)), _recordSize);

    /// <summary>Copies individual <paramref name="i"/>'s record into a new regular-heap byte array for immutable snapshots.</summary>
    internal byte[] CopyRecordBytes(int i)
    {
        var copy = new byte[_recordSize];
        RecordBytes(i).CopyTo(copy);
        return copy;
    }

    /// <summary>All bytes of individual <paramref name="i"/>'s record, specialised with a JIT-constant stride when fixed-size.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal Span<byte> RecordBytes<TGenome>(int i)
        where TGenome : IGenome<TGenome>, allows ref struct
        => new(Unsafe.AsPointer(ref Record<TGenome>(i)), Stride<TGenome>());

    /// <summary>The records of all individuals.</summary>
    internal Span<byte> AllBytes => new(_base, _recordSize * Size);

    /// <summary>Creates a genome view over individual <paramref name="i"/>. Nothing is copied.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public TGenome View<TGenome>(int i)
        where TGenome : IGenome<TGenome>, allows ref struct
    {
        CheckGenome<TGenome>();
        return TGenome.Create(ref Record<TGenome>(i), _shape); // the default overload ignores the shape when not sized
    }

    /// <summary>Creates a genome view over individual <paramref name="i"/> without re-checking the storage's genome type.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal TGenome ViewUnchecked<TGenome>(int i)
        where TGenome : IGenome<TGenome>, allows ref struct
        => TGenome.Create(ref Record<TGenome>(i), _shape);

    /// <summary>Copies individual <paramref name="from"/> into <paramref name="target"/>[<paramref name="to"/>]: one block copy of the record.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void CopyTo(int from, PopulationStorage target, int to)
    {
        if (target._recordSize != _recordSize) ThrowRecordSizeMismatch();
        Unsafe.CopyBlock(ref target.Record(to), ref Record(from), (uint)_recordSize);
    }

    /// <summary>Like <see cref="CopyTo(int, PopulationStorage, int)"/>, specialised with a JIT-constant record size.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void CopyTo<TGenome>(int from, PopulationStorage target, int to)
        where TGenome : IGenome<TGenome>, allows ref struct
    {
        if (TGenome.IsSized)
        {
            CopyTo(from, target, to);
            return;
        }
        if (TGenome.RecordSize != _recordSize || TGenome.RecordSize != target._recordSize) ThrowRecordSizeMismatch();
        Unsafe.CopyBlock(ref target.Record<TGenome>(to), ref Record<TGenome>(from), (uint)TGenome.RecordSize);
    }

    /// <summary>Like <see cref="CopyTo{TGenome}(int, PopulationStorage, int)"/> when the caller owns both storages.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void CopyToUnchecked<TGenome>(int from, PopulationStorage target, int to)
        where TGenome : IGenome<TGenome>, allows ref struct
        => Unsafe.CopyBlock(ref target.Record<TGenome>(to), ref Record<TGenome>(from), (uint)Stride<TGenome>());

    /// <summary>Throws unless the records are <typeparamref name="TGenome"/>'s: a JIT-time constant compare for genomes of fixed size.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void CheckGenome<TGenome>()
        where TGenome : IGenome<TGenome>, allows ref struct
    {
        if (TGenome.IsSized ? _shape?.GetType() != TGenome.ShapeType : TGenome.RecordSize != _recordSize) ThrowRecordSizeMismatch();
    }

    private void ThrowIndex(int i) => throw new ArgumentOutOfRangeException(nameof(i), i, $"Must be in [0, {Size}).");

    private void ThrowRange(int start, int end) => throw new ArgumentOutOfRangeException(nameof(start), $"Range [{start}, {end}) must lie within [0, {Size}].");

    private static void ThrowRecordSizeMismatch()
        => throw new ArgumentException("The record size does not match: the storage was created for a different genome.");
}
