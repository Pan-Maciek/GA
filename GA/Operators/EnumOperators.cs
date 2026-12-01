namespace GA;

/// <summary>
/// Operators for enum genes. An enum gene stores the index of one of the enum's declared values in the
/// bit range [offset, offset + bits), using the fewest bits that fit <c>count</c> values. Every operator
/// writes a whole index below <c>count</c>, so a gene always holds a declared value: bit patterns at or
/// above <c>count</c> (e.g. index 3 of a 3-value enum in 2 bits) are never produced.
/// </summary>
public static class EnumOperators
{
    /// <summary>Picks one of the <paramref name="count"/> values uniformly.</summary>
    public static void Randomize(Span<ulong> bits, int offset, int bitCount, int count, ref Rng rng) =>
        BitCodec.Write(bits, offset, bitCount, (ulong)rng.NextInt(count));

    /// <summary>With probability <paramref name="rate"/>, replaces the value with a different one chosen uniformly.</summary>
    public static void Reset(Span<ulong> bits, int offset, int bitCount, int count, float rate, ref Rng rng)
    {
        if (count < 2 || rng.NextDouble() >= rate) return;
        int current = (int)BitCodec.Read(bits, offset, bitCount);
        int next = rng.NextInt(count - 1);
        if (next >= current) next++; // skip the current value: a mutation always changes the gene
        BitCodec.Write(bits, offset, bitCount, (ulong)next);
    }

    /// <summary>The child takes the whole value of a random parent (never a mix of their bits).</summary>
    public static void Uniform(ReadOnlySpan<ulong> a, ReadOnlySpan<ulong> b, Span<ulong> child, int offset, int bitCount, ref Rng rng)
    {
        ulong value = BitCodec.Read((rng.NextUInt64() & 1) == 0 ? a : b, offset, bitCount);
        BitCodec.Write(child, offset, bitCount, value);
    }
}
