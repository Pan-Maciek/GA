
namespace GA;

/// <summary>
/// Operators for the packed bit block. Every operator works on the bit range
/// [offset, offset + count) and leaves the other bits of the touched words alone.
/// Crossovers are alias-safe: <c>child</c> may be the same memory as <c>a</c> or <c>b</c>.
/// </summary>
public static class BitOperators
{
    public static void Randomize(Span<ulong> bits, int offset, int count, ref Rng rng)
    {
        for (int w = offset >> 6, end = offset + count; count > 0 && w <= (end - 1) >> 6; w++)
        {
            ulong m = RangeMask(w, offset, end);
            bits[w] = (bits[w] & ~m) | (rng.NextUInt64() & m);
        }
    }

    /// <summary>Flips each bit independently with probability <paramref name="rate"/>.</summary>
    public static void Flip(Span<ulong> bits, int offset, int count, float rate, ref Rng rng)
    {
        if (count < GeometricSkip.BernoulliThreshold)
        {
            for (int p = offset, end = offset + count; p < end; p++)
                if (rng.NextDouble() < rate) bits[p >> 6] ^= 1UL << (p & 63);
            return;
        }
        Flip(bits, offset, count, new GeometricSkip(rate), ref rng);
    }

    /// <summary>Flips each bit independently using a precomputed <see cref="GeometricSkip"/>.</summary>
    public static void Flip(Span<ulong> bits, int offset, int count, GeometricSkip skip, ref Rng rng)
    {
        if (count < GeometricSkip.BernoulliThreshold)
        {
            float rate = skip.Rate;
            for (int p = offset, end = offset + count; p < end; p++)
                if (rng.NextDouble() < rate) bits[p >> 6] ^= 1UL << (p & 63);
            return;
        }
        for (int i = skip.Next(ref rng); i < count; i += 1 + skip.Next(ref rng))
        {
            int p = offset + i;
            bits[p >> 6] ^= 1UL << (p & 63);
        }
    }

    public static void Uniform(ReadOnlySpan<ulong> a, ReadOnlySpan<ulong> b, Span<ulong> child, int offset, int count, ref Rng rng)
    {
        for (int w = offset >> 6, end = offset + count; count > 0 && w <= (end - 1) >> 6; w++)
        {
            ulong m = RangeMask(w, offset, end);
            ulong pick = rng.NextUInt64();
            ulong mixed = (a[w] & pick) | (b[w] & ~pick);
            child[w] = (child[w] & ~m) | (mixed & m);
        }
    }

    public static void SinglePoint(ReadOnlySpan<ulong> a, ReadOnlySpan<ulong> b, Span<ulong> child, int offset, int count, ref Rng rng)
    {
        int cut = offset + rng.NextInt(count + 1);
        Splice(a, b, child, offset, cut, offset + count);
    }

    public static void TwoPoint(ReadOnlySpan<ulong> a, ReadOnlySpan<ulong> b, Span<ulong> child, int offset, int count, ref Rng rng)
    {
        int p = rng.NextInt(count + 1), q = rng.NextInt(count + 1);
        if (p > q) (p, q) = (q, p);
        // [offset, offset+p) and [offset+q, end) from a, [offset+p, offset+q) from b; each word written once.
        int end = offset + count, from = offset + p, to = offset + q;
        for (int w = offset >> 6; count > 0 && w <= (end - 1) >> 6; w++)
        {
            ulong m = RangeMask(w, offset, end);
            ulong fromB = RangeMask(w, from, to);
            child[w] = (child[w] & ~m) | (a[w] & m & ~fromB) | (b[w] & fromB);
        }
    }

    /// <summary>Bits [start, cut) from <paramref name="a"/>, [cut, end) from <paramref name="b"/>.</summary>
    private static void Splice(ReadOnlySpan<ulong> a, ReadOnlySpan<ulong> b, Span<ulong> child, int start, int cut, int end)
    {
        for (int w = start >> 6; end > start && w <= (end - 1) >> 6; w++)
        {
            ulong m = RangeMask(w, start, end);
            ulong fromA = m & RangeMask(w, start, cut);
            child[w] = (child[w] & ~m) | (a[w] & fromA) | (b[w] & m & ~fromA);
        }
    }

    /// <summary>Mask of the bits of word <paramref name="w"/> that fall within [start, end).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static ulong RangeMask(int w, int start, int end)
    {
        int lo = Math.Max(start - (w << 6), 0);
        int hi = Math.Min(end - (w << 6), 64);
        if (hi <= lo) return 0;
        ulong upper = hi == 64 ? ~0UL : (1UL << hi) - 1;
        return upper & ~((1UL << lo) - 1);
    }
}
