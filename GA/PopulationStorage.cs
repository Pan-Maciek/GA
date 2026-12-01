using System.Runtime.CompilerServices;

namespace GA;

/// <summary>
/// Flat storage for a whole population: one array per lane, genome <c>i</c> owns the
/// contiguous slice <c>[i * stride, (i + 1) * stride)</c> of each lane.
/// </summary>
public sealed class PopulationStorage
{
    private readonly float[] _singles;
    private readonly double[] _doubles;
    private readonly int[] _ints;
    private readonly ulong[] _bits;

    public PopulationStorage(GenomeLayout layout, int size)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(size);
        Layout = layout;
        Size = size;
        _singles = layout.Singles == 0 ? [] : new float[checked(layout.Singles * size)];
        _doubles = layout.Doubles == 0 ? [] : new double[checked(layout.Doubles * size)];
        _ints = layout.Ints == 0 ? [] : new int[checked(layout.Ints * size)];
        _bits = layout.BitWords == 0 ? [] : new ulong[checked(layout.BitWords * size)];
    }

    public GenomeLayout Layout { get; }
    public int Size { get; }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Span<float> Singles(int i) => _singles.AsSpan(i * Layout.Singles, Layout.Singles);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Span<double> Doubles(int i) => _doubles.AsSpan(i * Layout.Doubles, Layout.Doubles);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Span<int> Ints(int i) => _ints.AsSpan(i * Layout.Ints, Layout.Ints);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Span<ulong> Bits(int i) => _bits.AsSpan(i * Layout.BitWords, Layout.BitWords);

    /// <summary>Creates a genome view over individual <paramref name="i"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public TGenome View<TGenome>(int i)
        where TGenome : IGenome<TGenome>, allows ref struct
        => TGenome.Create(Singles(i), Doubles(i), Ints(i), Bits(i));

    /// <summary>Copies all genes of individual <paramref name="from"/> into <paramref name="target"/>[<paramref name="to"/>].</summary>
    public void CopyTo(int from, PopulationStorage target, int to)
    {
        Singles(from).CopyTo(target.Singles(to));
        Doubles(from).CopyTo(target.Doubles(to));
        Ints(from).CopyTo(target.Ints(to));
        Bits(from).CopyTo(target.Bits(to));
    }
}
