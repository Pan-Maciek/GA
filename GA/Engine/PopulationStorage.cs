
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

    /// <param name="recordSize">Bytes per individual; a multiple of 8 so every record stays 8-byte aligned.</param>
    /// <param name="size">Number of individuals.</param>
    public PopulationStorage(int recordSize, int size)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(recordSize);
        ArgumentOutOfRangeException.ThrowIfNegative(size);
        if (recordSize % 8 != 0)
            throw new ArgumentOutOfRangeException(nameof(recordSize), recordSize, "Must be a multiple of 8.");
        Size = size;
        _recordSize = recordSize;
        _buffer = GC.AllocateArray<byte>(checked(recordSize * size + CacheLine - 1), pinned: true);
        byte* raw = (byte*)Unsafe.AsPointer(ref _buffer[0]);
        _base = (byte*)(((nint)raw + (CacheLine - 1)) & ~(nint)(CacheLine - 1));
    }

    /// <summary>Storage for <paramref name="size"/> individuals of <typeparamref name="TGenome"/>.</summary>
    public static PopulationStorage For<TGenome>(int size)
        where TGenome : IGenome<TGenome>, allows ref struct
        => new(TGenome.RecordSize, size);

    /// <summary>Number of individuals.</summary>
    public int Size { get; }

    /// <summary>Size in bytes of one individual's record.</summary>
    public int RecordSize => _recordSize;

    /// <summary>The first byte of individual <paramref name="i"/>'s record.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ref byte Record(int i)
    {
        if ((uint)i >= (uint)Size) ThrowIndex(i);
        return ref *(_base + (nint)i * _recordSize);
    }

    /// <summary>Validates [<paramref name="start"/>, <paramref name="end"/>) once for <typeparamref name="TGenome"/> and returns the start byte.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ref byte RecordRange<TGenome>(int start, int end)
        where TGenome : IGenome<TGenome>, allows ref struct
    {
        if (TGenome.RecordSize != _recordSize) ThrowRecordSizeMismatch();
        if ((uint)start > (uint)end || (uint)end > (uint)Size) ThrowRange(start, end);
        return ref *(_base + (nint)start * TGenome.RecordSize);
    }

    /// <summary>All bytes of individual <paramref name="i"/>'s record.</summary>
    public Span<byte> RecordBytes(int i) => new(Unsafe.AsPointer(ref Record(i)), _recordSize);

    /// <summary>The records of all individuals.</summary>
    internal Span<byte> AllBytes => new(_base, _recordSize * Size);

    /// <summary>Creates a genome view over individual <paramref name="i"/>. Nothing is copied.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public TGenome View<TGenome>(int i)
        where TGenome : IGenome<TGenome>, allows ref struct
    {
        if (TGenome.RecordSize != _recordSize) ThrowRecordSizeMismatch(); // a JIT-time constant compare
        return TGenome.Create(ref Record(i));
    }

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
        if (TGenome.RecordSize != _recordSize || TGenome.RecordSize != target._recordSize) ThrowRecordSizeMismatch();
        Unsafe.CopyBlock(ref target.Record(to), ref Record(from), (uint)TGenome.RecordSize);
    }

    private void ThrowIndex(int i) => throw new ArgumentOutOfRangeException(nameof(i), i, $"Must be in [0, {Size}).");

    private void ThrowRange(int start, int end) => throw new ArgumentOutOfRangeException(nameof(start), $"Range [{start}, {end}) must lie within [0, {Size}].");

    private static void ThrowRecordSizeMismatch()
        => throw new ArgumentException("The record size does not match: the storage was created for a different genome.");
}
