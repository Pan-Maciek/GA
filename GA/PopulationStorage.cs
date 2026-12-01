using System.Runtime.CompilerServices;

namespace GA;

/// <summary>
/// Flat storage for a whole population: one contiguous record of <see cref="GenomeLayout.Stride"/> bytes per
/// individual, individual <c>i</c> at byte <c>i * stride</c>. Inside a record the lanes sit at the offsets given by
/// <see cref="GenomeLayout"/>, so every gene of an individual is in one place in memory.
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
    private readonly int _stride;

    public PopulationStorage(GenomeLayout layout, int size)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(size);
        Layout = layout;
        Size = size;
        _stride = layout.Stride;
        _buffer = GC.AllocateArray<byte>(checked(_stride * size + CacheLine - 1), pinned: true);
        byte* raw = (byte*)Unsafe.AsPointer(ref _buffer[0]);
        _base = (byte*)(((nint)raw + (CacheLine - 1)) & ~(nint)(CacheLine - 1));
    }

    public GenomeLayout Layout { get; }
    public int Size { get; }

    /// <summary>Size in bytes of one individual's record.</summary>
    public int Stride => _stride;

    /// <summary>The first byte of individual <paramref name="i"/>'s record.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ref byte Record(int i)
    {
        if ((uint)i >= (uint)Size) ThrowIndex(i);
        return ref *(_base + (nint)i * _stride);
    }

    /// <summary>All bytes of individual <paramref name="i"/>'s record.</summary>
    public Span<byte> RecordBytes(int i) => new(Unsafe.AsPointer(ref Record(i)), _stride);

    public Span<float> Singles(int i) => Lane<float>(i, Layout.SinglesOffset, Layout.Singles);
    public Span<double> Doubles(int i) => Lane<double>(i, Layout.DoublesOffset, Layout.Doubles);
    public Span<int> Ints(int i) => Lane<int>(i, Layout.IntsOffset, Layout.Ints);
    public Span<ulong> Bits(int i) => Lane<ulong>(i, Layout.BitsOffset, Layout.BitWords);

    /// <summary>Creates a genome view over individual <paramref name="i"/>. Nothing is copied.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public TGenome View<TGenome>(int i)
        where TGenome : IGenome<TGenome>, allows ref struct
        => TGenome.Create(ref Record(i));

    /// <summary>Copies individual <paramref name="from"/> into <paramref name="target"/>[<paramref name="to"/>]: one block copy of the record.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void CopyTo(int from, PopulationStorage target, int to)
    {
        if (target._stride != _stride) ThrowLayoutMismatch();
        Unsafe.CopyBlockUnaligned(ref target.Record(to), ref Record(from), (uint)_stride);
    }

    private Span<T> Lane<T>(int i, int offset, int count) where T : unmanaged
        => new((byte*)Unsafe.AsPointer(ref Record(i)) + offset, count);

    private void ThrowIndex(int i) => throw new ArgumentOutOfRangeException(nameof(i), i, $"Must be in [0, {Size}).");

    private static void ThrowLayoutMismatch() => throw new ArgumentException("Both populations must use the same genome layout.");
}
