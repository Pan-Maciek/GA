namespace GA;

/// <summary>
/// Operators for the packed bit block. Every operator works on the bit range
/// [offset, offset + count) and leaves the other bits of the touched words alone.
/// Crossovers are alias-safe: <c>child</c> may be the same memory as <c>a</c> or <c>b</c>.
/// </summary>
/// <remarks>
/// Ranges of up to three words take a short masked loop that stays inlinable; wider ones go to a separate method that
/// writes interior words whole (no mask, no read of the child's old value).
/// </remarks>
public static class BitOperators
{
    public static void Randomize(Span<ulong> bits, int offset, int count, ref Rng rng)
    {
        if (count <= 0) return;
        int first = offset >> 6, last = (offset + count - 1) >> 6;
        if (last - first > 2)
        {
            RandomizeWide(bits, offset, count, ref rng);
            return;
        }
        for (int w = first, end = offset + count; w <= last; w++)
        {
            ulong m = RangeMask(w, offset, end);
            bits[w] = (bits[w] & ~m) | (rng.NextUInt64() & m);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void RandomizeWide(Span<ulong> bits, int offset, int count, ref Rng rng)
    {
        Rng r = rng;
        int end = offset + count;
        int first = offset >> 6, last = (end - 1) >> 6;
        ulong firstMask = ~0UL << (offset & 63);
        bits[first] = (bits[first] & ~firstMask) | (r.NextUInt64() & firstMask);
        for (int w = first + 1; w < last; w++)
            bits[w] = r.NextUInt64();
        int rem = end & 63;
        ulong lastMask = rem == 0 ? ~0UL : (1UL << rem) - 1;
        bits[last] = (bits[last] & ~lastMask) | (r.NextUInt64() & lastMask);
        rng = r;
    }

    /// <summary>Flips each bit independently with probability <paramref name="rate"/>.</summary>
    public static void Flip(Span<ulong> bits, int offset, int count, float rate, ref Rng rng)
    {
        if (count >= GeometricSkip.BernoulliThreshold)
        {
            Flip(bits, offset, count, new GeometricSkip(rate), ref rng);
            return;
        }
        Rng r = rng;
        ulong chance = Rng.ChanceThreshold(rate);
        for (int p = offset, end = offset + count; p < end; p++)
            if (r.Chance(chance)) bits[p >> 6] ^= 1UL << (p & 63);
        rng = r;
    }

    /// <summary>Flips each bit independently using a precomputed <see cref="GeometricSkip"/>.</summary>
    public static void Flip(Span<ulong> bits, int offset, int count, GeometricSkip skip, ref Rng rng)
    {
        if (count <= 0 || skip.IsNever) return;
        if (skip.IsEvery)
        {
            FlipAll(bits, offset, count);
            return;
        }
        if (count < GeometricSkip.BernoulliThreshold)
        {
            Flip(bits, offset, count, skip.Rate, ref rng);
            return;
        }
        Rng r = rng;
        for (int i = skip.Next(ref r); i < count; i += 1 + skip.Next(ref r))
        {
            int p = offset + i;
            bits[p >> 6] ^= 1UL << (p & 63);
        }
        rng = r;
    }

    private static void FlipAll(Span<ulong> bits, int offset, int count)
    {
        int end = offset + count;
        int first = offset >> 6, last = (end - 1) >> 6;
        if (first == last)
        {
            bits[first] ^= RangeMask(first, offset, end);
            return;
        }
        bits[first] ^= ~0UL << (offset & 63);
        for (int w = first + 1; w < last; w++)
            bits[w] = ~bits[w];
        int rem = end & 63;
        bits[last] ^= rem == 0 ? ~0UL : (1UL << rem) - 1;
    }

    public static void Uniform(ReadOnlySpan<ulong> a, ReadOnlySpan<ulong> b, Span<ulong> child, int offset, int count, ref Rng rng)
    {
        if (count <= 0) return;
        int first = offset >> 6, last = (offset + count - 1) >> 6;
        if (last - first > 2)
        {
            UniformWide(a, b, child, offset, count, ref rng);
            return;
        }
        for (int w = first, end = offset + count; w <= last; w++)
        {
            ulong m = RangeMask(w, offset, end);
            ulong pick = rng.NextUInt64();
            ulong mixed = (a[w] & pick) | (b[w] & ~pick);
            child[w] = (child[w] & ~m) | (mixed & m);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void UniformWide(ReadOnlySpan<ulong> a, ReadOnlySpan<ulong> b, Span<ulong> child, int offset, int count, ref Rng rng)
    {
        Rng r = rng;
        int end = offset + count;
        int first = offset >> 6, last = (end - 1) >> 6;
        {
            ulong m = ~0UL << (offset & 63);
            ulong pick = r.NextUInt64();
            ulong mixed = (a[first] & pick) | (b[first] & ~pick);
            child[first] = (child[first] & ~m) | (mixed & m);
        }
        for (int w = first + 1; w < last; w++)
        {
            ulong pick = r.NextUInt64();
            child[w] = (a[w] & pick) | (b[w] & ~pick);
        }
        {
            int rem = end & 63;
            ulong m = rem == 0 ? ~0UL : (1UL << rem) - 1;
            ulong pick = r.NextUInt64();
            ulong mixed = (a[last] & pick) | (b[last] & ~pick);
            child[last] = (child[last] & ~m) | (mixed & m);
        }
        rng = r;
    }

    public static void SinglePoint(ReadOnlySpan<ulong> a, ReadOnlySpan<ulong> b, Span<ulong> child, int offset, int count, ref Rng rng)
    {
        int cut = offset + rng.NextInt(count + 1);
        Splice(a, b, child, offset, cut, offset + count);
    }

    public static void TwoPoint(ReadOnlySpan<ulong> a, ReadOnlySpan<ulong> b, Span<ulong> child, int offset, int count, ref Rng rng)
    {
        (int p, int q) = CrossoverOperators.OrderedCuts(count, ref rng);
        if (count <= 0) return;
        // [offset, offset+p) and [offset+q, end) from a, [offset+p, offset+q) from b; each word written once.
        int end = offset + count, from = offset + p, to = offset + q;
        int first = offset >> 6, last = (end - 1) >> 6;
        if (last - first > 2)
        {
            TwoPointWide(a, b, child, offset, end, from, to);
            return;
        }
        for (int w = first; w <= last; w++)
        {
            ulong m = RangeMask(w, offset, end);
            ulong fromB = RangeMask(w, from, to);
            child[w] = (child[w] & ~m) | (a[w] & m & ~fromB) | (b[w] & fromB);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void TwoPointWide(ReadOnlySpan<ulong> a, ReadOnlySpan<ulong> b, Span<ulong> child, int offset, int end, int from, int to)
    {
        int first = offset >> 6, last = (end - 1) >> 6;
        // Copy interior regions with Span.CopyTo (SIMD memmove) and mask only boundary/cut words.
        SpliceWord(a, b, child, first, offset, end, from, to);
        int cutW1 = from >> 6, cutW2 = to >> 6;
        int wPos = first + 1;
        if (cutW1 > wPos)
        {
            int stop = Math.Min(cutW1, last);
            a[wPos..stop].CopyTo(child[wPos..stop]);
            wPos = stop;
        }
        while (wPos < last && wPos <= cutW2)
        {
            if (wPos > cutW1 && wPos < cutW2)
            {
                int stop = Math.Min(cutW2, last);
                b[wPos..stop].CopyTo(child[wPos..stop]);
                wPos = stop;
                continue;
            }
            ulong fromB = RangeMask(wPos, from, to);
            child[wPos] = (a[wPos] & ~fromB) | (b[wPos] & fromB);
            wPos++;
        }
        if (wPos < last)
            a[wPos..last].CopyTo(child[wPos..last]);
        SpliceWord(a, b, child, last, offset, end, from, to);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void SpliceWord(ReadOnlySpan<ulong> a, ReadOnlySpan<ulong> b, Span<ulong> child, int w, int start, int end, int from, int to)
    {
        ulong m = RangeMask(w, start, end);
        ulong fromB = RangeMask(w, from, to);
        child[w] = m == ~0UL
            ? (a[w] & ~fromB) | (b[w] & fromB)
            : (child[w] & ~m) | (a[w] & m & ~fromB) | (b[w] & fromB);
    }

    /// <summary>Bits [start, cut) from <paramref name="a"/>, [cut, end) from <paramref name="b"/>.</summary>
    private static void Splice(ReadOnlySpan<ulong> a, ReadOnlySpan<ulong> b, Span<ulong> child, int start, int cut, int end)
    {
        if (end <= start) return;
        int first = start >> 6, last = (end - 1) >> 6;
        if (last - first > 2)
        {
            SpliceWide(a, b, child, start, cut, end);
            return;
        }
        for (int w = first; w <= last; w++)
        {
            ulong m = RangeMask(w, start, end);
            ulong fromA = m & RangeMask(w, start, cut);
            child[w] = (child[w] & ~m) | (a[w] & fromA) | (b[w] & m & ~fromA);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void SpliceWide(ReadOnlySpan<ulong> a, ReadOnlySpan<ulong> b, Span<ulong> child, int start, int cut, int end)
    {
        int first = start >> 6, last = (end - 1) >> 6;
        SpliceWord(a, b, child, first, start, end, cut, end);
        int cutW = cut >> 6;
        int wPos = first + 1;
        if (cutW > wPos)
        {
            int stop = Math.Min(cutW, last);
            a[wPos..stop].CopyTo(child[wPos..stop]);
            wPos = stop;
        }
        if (wPos < last && wPos == cutW)
        {
            ulong fromA = RangeMask(wPos, start, cut);
            child[wPos] = (a[wPos] & fromA) | (b[wPos] & ~fromA);
            wPos++;
        }
        if (wPos < last)
            b[wPos..last].CopyTo(child[wPos..last]);
        SpliceWord(a, b, child, last, start, end, cut, end);
    }

    /// <summary>
    /// Binomial crossover for Differential Evolution on mixed genomes: each bit in [<paramref name="offset"/>,
    /// <paramref name="offset"/> + <paramref name="count"/>) comes from <paramref name="donor"/> with probability
    /// <paramref name="crossoverRate"/> (and unconditionally at <paramref name="forcedIndex"/>), otherwise from <paramref name="target"/>.
    /// </summary>
    public static void Binomial(
        ReadOnlySpan<ulong> target, ReadOnlySpan<ulong> donor, Span<ulong> trial,
        int offset, int count, float crossoverRate, int forcedIndex, ref Rng rng)
    {
        if (count <= 0) return;
        Rng r = rng;
        ulong crThreshold = Rng.ChanceThreshold(crossoverRate);
        int end = offset + count;
        int first = offset >> 6, last = (end - 1) >> 6;
        for (int w = first; w <= last; w++)
        {
            ulong rangeMask = RangeMask(w, offset, end);
            int bitStart = Math.Max(offset, w << 6);
            int bitEnd = Math.Min(end, (w + 1) << 6);
            ulong pick = 0;
            for (int p = bitStart; p < bitEnd; p++)
            {
                if (p - offset == forcedIndex || r.Chance(crThreshold))
                    pick |= 1UL << (p & 63);
            }
            ulong blended = (target[w] & ~pick) | (donor[w] & pick);
            trial[w] = (trial[w] & ~rangeMask) | (blended & rangeMask);
        }
        rng = r;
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
