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
        ResetSingle(bits, offset, bitCount, count, ref rng);
    }

    /// <summary>Replaces the value with a different one chosen uniformly, for sure. For generated code.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void ResetSingle(Span<ulong> bits, int offset, int bitCount, int count, ref Rng rng)
    {
        if (count < 2) return;
        int current = (int)BitCodec.Read(bits, offset, bitCount);
        int next = rng.NextInt(count - 1);
        if (next >= current) next++; // skip the current value: a mutation always changes the gene
        BitCodec.Write(bits, offset, bitCount, (ulong)next);
    }

    /// <summary>Replaces one item with a different declared value chosen uniformly, for sure. For generated code.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void ResetSingle<T>(ref T gene, ReadOnlySpan<T> values, ref Rng rng) where T : unmanaged
    {
        if (values.Length >= 2) gene = Other(gene, values, ref rng);
    }

    /// <summary>The child takes the whole value of a random parent (never a mix of their bits).</summary>
    public static void Uniform(ReadOnlySpan<ulong> a, ReadOnlySpan<ulong> b, Span<ulong> child, int offset, int bitCount, ref Rng rng)
    {
        // Both parents are read and blended with a mask: the pick is random, so a branch on it mispredicts half the time.
        ulong fromB = 0UL - (rng.NextUInt64() & 1);
        ulong value = (BitCodec.Read(a, offset, bitCount) & ~fromB) | (BitCodec.Read(b, offset, bitCount) & fromB);
        BitCodec.Write(child, offset, bitCount, value);
    }

    /// <summary>Fills a <c>Span&lt;TEnum&gt;</c> gene with declared values chosen uniformly.</summary>
    public static void Randomize<T>(Span<T> genes, ReadOnlySpan<T> values, ref Rng rng) where T : unmanaged
    {
        Rng r = rng;
        for (int i = 0; i < genes.Length; i++) genes[i] = values[r.NextInt(values.Length)];
        rng = r;
    }

    /// <summary>Replaces each item, with probability <paramref name="rate"/>, by a different declared value chosen uniformly.</summary>
    public static void Reset<T>(Span<T> genes, ReadOnlySpan<T> values, float rate, ref Rng rng) where T : unmanaged
    {
        if (genes.Length >= GeometricSkip.BernoulliThreshold)
        {
            Reset(genes, values, new GeometricSkip(rate), ref rng);
            return;
        }
        if (values.Length < 2) return;
        Rng r = rng;
        ulong chance = Rng.ChanceThreshold(rate);
        for (int i = 0; i < genes.Length; i++)
            if (r.Chance(chance)) genes[i] = Other(genes[i], values, ref r);
        rng = r;
    }

    /// <summary>Like the overload with a rate, using a precomputed <see cref="GeometricSkip"/>.</summary>
    public static void Reset<T>(Span<T> genes, ReadOnlySpan<T> values, GeometricSkip skip, ref Rng rng) where T : unmanaged
    {
        if (genes.Length < GeometricSkip.BernoulliThreshold)
        {
            Reset(genes, values, skip.Rate, ref rng);
            return;
        }
        if (values.Length < 2) return;
        Rng r = rng;
        for (int i = skip.Next(ref r); i < genes.Length; i += 1 + skip.Next(ref r))
            genes[i] = Other(genes[i], values, ref r);
        rng = r;
    }

    /// <summary>Binomial crossover for a single bit-packed enum gene.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void BinomialBits(
        ReadOnlySpan<ulong> target, ReadOnlySpan<ulong> donor, Span<ulong> trial,
        int offset, int bitCount, float crossoverRate, bool force, ref Rng rng)
        => BinomialBits(target, donor, trial, offset, bitCount, Rng.ChanceThreshold(crossoverRate), force, ref rng);

    /// <summary>Binomial crossover for a single bit-packed enum gene with precomputed threshold.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void BinomialBits(
        ReadOnlySpan<ulong> target, ReadOnlySpan<ulong> donor, Span<ulong> trial,
        int offset, int bitCount, ulong crThreshold, bool force, ref Rng rng)
    {
        ulong value = (force || rng.Chance(crThreshold))
            ? BitCodec.Read(donor, offset, bitCount)
            : BitCodec.Read(target, offset, bitCount);
        BitCodec.Write(trial, offset, bitCount, value);
    }

    /// <summary>Binomial crossover for a <c>Span&lt;TEnum&gt;</c> gene.</summary>
    public static void Binomial<T>(
        ReadOnlySpan<T> target, ReadOnlySpan<T> donor, Span<T> trial,
        float crossoverRate, int forcedIndex, ref Rng rng) where T : unmanaged
    {
        Rng r = rng;
        ulong crThreshold = Rng.ChanceThreshold(crossoverRate);
        for (int i = 0; i < trial.Length; i++)
            trial[i] = (i == forcedIndex || r.Chance(crThreshold)) ? donor[i] : target[i];
        rng = r;
    }

    /// <summary>A uniform choice among the values other than <paramref name="current"/>: the last one stands in for it.</summary>
    private static T Other<T>(T current, ReadOnlySpan<T> values, ref Rng rng) where T : unmanaged
    {
        T value = values[rng.NextInt(values.Length - 1)];
        return EqualityComparer<T>.Default.Equals(value, current) ? values[^1] : value;
    }
}
