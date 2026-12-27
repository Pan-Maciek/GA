
namespace GA;

/// <summary>
/// Several nested genomes of one type, laid out one after another inside the parent's record:
/// <c>[Gene(Length = 4)] public partial GenomeSpan&lt;Wheel&gt; Wheels { get; }</c>.
/// </summary>
/// <remarks>
/// <para>
/// A <c>Span&lt;T&gt;</c> of genomes is impossible (they are ref structs), so this is the equivalent. The indexer returns a
/// <typeparamref name="TGenome"/> view over item <c>i</c>'s bytes: nothing is copied, writes through it change the
/// parent's record, and <c>foreach</c> works without allocating.
/// </para>
/// <para>
/// Item <c>i</c> starts at byte <c>i * TGenome.RecordSize</c> of the span. Like the views the generator emits, the span
/// does not check that its memory is large enough; only the generated parent creates one.
/// </para>
/// </remarks>
public readonly ref struct GenomeSpan<TGenome>
    where TGenome : IGenome<TGenome>, allows ref struct
{
    private readonly ref byte _data;

    /// <summary>For generated code: <paramref name="length"/> records of <c>TGenome.RecordSize</c> bytes, starting at <paramref name="data"/>.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public GenomeSpan(ref byte data, int length)
    {
        _data = ref data;
        Length = length;
    }

    /// <summary>Number of genomes.</summary>
    public int Length { get; }

    /// <summary>A view over genome <paramref name="index"/>. Throws <see cref="IndexOutOfRangeException"/> when it is outside [0, <see cref="Length"/>).</summary>
    public TGenome this[int index]
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get
        {
            if ((uint)index >= (uint)Length) ThrowIndex();
            return TGenome.Create(ref Unsafe.Add(ref _data, (nint)index * TGenome.RecordSize));
        }
    }

    /// <summary>Enumerates the genomes, so <c>foreach (var wheel in car.Wheels)</c> works.</summary>
    public Enumerator GetEnumerator() => new(this);

    private static void ThrowIndex() => throw new IndexOutOfRangeException("Index was outside the bounds of the genome span.");

    /// <summary>Enumerator for <c>foreach</c>; a ref struct, so it never allocates.</summary>
    public ref struct Enumerator
    {
        private ref byte _current;
        private int _remaining;
        private bool _started;

        internal Enumerator(GenomeSpan<TGenome> span)
        {
            _current = ref span._data;
            _remaining = span.Length;
            _started = false;
        }

        public readonly TGenome Current
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => TGenome.Create(ref _current);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool MoveNext()
        {
            if (_remaining <= 0) return false;
            if (_started) _current = ref Unsafe.Add(ref _current, TGenome.RecordSize);
            else _started = true;
            _remaining--;
            return true;
        }
    }
}
