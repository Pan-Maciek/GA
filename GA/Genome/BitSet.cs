
namespace GA;

/// <summary>
/// A fixed number of flags, one bit each, inside a genome's record:
/// <c>[Gene(Length = 200)] public partial BitSet Selected { get; }</c>.
/// </summary>
/// <remarks>
/// A view: nothing is copied, and writes change the genome. It starts on its own 64-bit word and the unused bits of the
/// last word are always 0, so every operation works on whole words (popcnt, tzcnt and SIMD where the CPU has them).
/// </remarks>
public readonly ref struct BitSet
{
    private readonly ref ulong _words;
    private readonly int _length;

    /// <summary>Used by generated code: <paramref name="length"/> bits starting at <paramref name="words"/>, unused bits 0.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public BitSet(ref ulong words, int length)
    {
        _words = ref words;
        _length = length;
    }

    /// <summary>Number of flags, set or not.</summary>
    public int Length => _length;

    /// <summary>The flags as 64-bit words: flag i is bit i % 64 of word i / 64. Unused bits are 0.</summary>
    public ReadOnlySpan<ulong> Words => Storage;

    private Span<ulong> Storage => MemoryMarshal.CreateSpan(ref _words, (int)(((uint)_length + 63) >> 6));

    /// <summary>Flag <paramref name="index"/>. To write through a genome property directly, use <see cref="Set"/>.</summary>
    /// <exception cref="IndexOutOfRangeException"><paramref name="index"/> is outside [0, <see cref="Length"/>).</exception>
    public bool this[int index]
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => (WordOf(index) >> index & 1) != 0; // shifts use the low 6 bits of the count
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        set => Set(index, value);
    }

    /// <summary>Sets or clears flag <paramref name="index"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Set(int index, bool value)
    {
        ref ulong word = ref WordOf(index);
        word = word & ~(1UL << index) | (value ? 1UL : 0UL) << index;
    }

    /// <summary>Inverts flag <paramref name="index"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Flip(int index) => WordOf(index) ^= 1UL << index;

    /// <summary>Number of flags that are set.</summary>
    public int CountSet()
    {
        ReadOnlySpan<ulong> words = Storage;
        int c0 = 0, c1 = 0, c2 = 0, c3 = 0, i = 0;
        for (; i <= words.Length - 4; i += 4)
        {
            c0 += BitOperations.PopCount(words[i]);
            c1 += BitOperations.PopCount(words[i + 1]);
            c2 += BitOperations.PopCount(words[i + 2]);
            c3 += BitOperations.PopCount(words[i + 3]);
        }
        int total = (c0 + c1) + (c2 + c3);
        for (; i < words.Length; i++) total += BitOperations.PopCount(words[i]);
        return total;
    }

    /// <summary>Clears every flag.</summary>
    public void Clear() => Storage.Clear();

    /// <summary>Keeps only the flags also set in <paramref name="other"/>.</summary>
    public void And(BitSet other) => Combine<AndOperation>(other);

    /// <summary>Also sets the flags set in <paramref name="other"/>.</summary>
    public void Or(BitSet other) => Combine<OrOperation>(other);

    /// <summary>Inverts the flags set in <paramref name="other"/>.</summary>
    public void Xor(BitSet other) => Combine<XorOperation>(other);

    /// <summary>The indices of the set flags, ascending: <c>foreach (int i in g.Selected.SetBits)</c>.</summary>
    /// <remarks>Do not change the set while enumerating: changes to the current word are not seen.</remarks>
    public SetBitEnumerator SetBits => new(Storage);

    /// <summary>One character per flag, flag 0 first, e.g. <c>0110</c>.</summary>
    public override string ToString()
    {
        Span<char> text = _length <= 256 ? stackalloc char[_length] : new char[_length];
        for (int i = 0; i < text.Length; i++) text[i] = this[i] ? '1' : '0';
        return new string(text);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private ref ulong WordOf(int index)
    {
        if ((uint)index >= (uint)_length) ThrowIndex();
        return ref Unsafe.Add(ref _words, index >> 6);
    }

    private static void ThrowIndex() => throw new IndexOutOfRangeException();

    private void Combine<TOperation>(BitSet other) where TOperation : struct, IOperation
    {
        if (other._length != _length) throw new ArgumentException($"The sets differ in length: {_length} and {other._length}.", nameof(other));
        Span<ulong> a = Storage;
        ReadOnlySpan<ulong> b = other.Storage;
        int i = 0, len = a.Length;
        if (Vector.IsHardwareAccelerated && len >= Vector<ulong>.Count)
        {
            int width = Vector<ulong>.Count;
            ref ulong ra = ref MemoryMarshal.GetReference(a);
            ref ulong rb = ref MemoryMarshal.GetReference(b);
            for (; i <= len - width; i += width)
                TOperation.Apply(Vector.LoadUnsafe(ref ra, (nuint)i), Vector.LoadUnsafe(ref rb, (nuint)i)).StoreUnsafe(ref ra, (nuint)i);
        }
        for (; i < len; i++) a[i] = TOperation.Apply(a[i], b[i]);
    }

    private interface IOperation
    {
        static abstract ulong Apply(ulong a, ulong b);
        static abstract Vector<ulong> Apply(Vector<ulong> a, Vector<ulong> b);
    }

    private readonly struct AndOperation : IOperation
    {
        public static ulong Apply(ulong a, ulong b) => a & b;
        public static Vector<ulong> Apply(Vector<ulong> a, Vector<ulong> b) => a & b;
    }

    private readonly struct OrOperation : IOperation
    {
        public static ulong Apply(ulong a, ulong b) => a | b;
        public static Vector<ulong> Apply(Vector<ulong> a, Vector<ulong> b) => a | b;
    }

    private readonly struct XorOperation : IOperation
    {
        public static ulong Apply(ulong a, ulong b) => a ^ b;
        public static Vector<ulong> Apply(Vector<ulong> a, Vector<ulong> b) => a ^ b;
    }

    /// <summary>Enumerates the indices of set flags without allocating.</summary>
    public ref struct SetBitEnumerator
    {
        private readonly ReadOnlySpan<ulong> _words;
        private ulong _rest; // set bits of the current word not returned yet
        private int _word;

        internal SetBitEnumerator(ReadOnlySpan<ulong> words)
        {
            _words = words;
            _word = -1;
        }

        public int Current { get; private set; }

        public readonly SetBitEnumerator GetEnumerator() => this;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool MoveNext()
        {
            while (_rest == 0)
            {
                if (++_word >= _words.Length) return false;
                _rest = _words[_word];
            }
            Current = (_word << 6) + BitOperations.TrailingZeroCount(_rest);
            _rest &= _rest - 1; // drop the lowest set bit
            return true;
        }
    }
}
