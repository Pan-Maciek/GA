using System.Runtime.Intrinsics.X86;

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
    // Below this many whole words, seeding the 4-lane generator costs more than it saves.
    private const int MinSimdWords = 16;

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
        int w = first;
        int loBit = offset & 63;
        if (loBit != 0)
        {
            ulong firstMask = ~0UL << loBit;
            bits[w] = (bits[w] & ~firstMask) | (r.NextUInt64() & firstMask);
            w++;
        }
        int fullEnd = (end & 63) == 0 ? last + 1 : last;
        if (Avx2.IsSupported && fullEnd - w >= MinSimdWords && bits.Length >= fullEnd)
        {
            ref ulong rDst = ref MemoryMarshal.GetReference(bits);
            var simd = new Rng4x64(ref r);
            for (; w <= fullEnd - 4; w += 4)
                simd.NextUInt64PlusPlus().StoreUnsafe(ref rDst, (nuint)w);
        }
        for (; w < fullEnd; w++)
            bits[w] = r.NextUInt64();
        if (fullEnd == last)
        {
            ulong lastMask = (1UL << (end & 63)) - 1;
            bits[last] = (bits[last] & ~lastMask) | (r.NextUInt64() & lastMask);
        }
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
        if (skip.Rate == 0.5f && count >= 16)
        {
            FlipHalf(bits, offset, count, ref rng);
            return;
        }
        if (Avx2.IsSupported && skip.Rate >= 0.15f && count >= 32)
        {
            FlipHighRate(bits, offset, count, skip.Rate, ref rng);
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

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void FlipHalf(Span<ulong> bits, int offset, int count, ref Rng rng)
    {
        Rng r = rng;
        int end = offset + count;
        int first = offset >> 6, last = (end - 1) >> 6;
        if (first == last)
        {
            bits[first] ^= r.NextUInt64() & RangeMask(first, offset, end);
            rng = r;
            return;
        }
        int w = first;
        int loBit = offset & 63;
        if (loBit != 0)
        {
            bits[w] ^= r.NextUInt64() & (~0UL << loBit);
            w++;
        }
        int fullEnd = (end & 63) == 0 ? last + 1 : last;
        if (Avx2.IsSupported && fullEnd - w >= MinSimdWords && bits.Length >= fullEnd)
        {
            ref ulong rDst = ref MemoryMarshal.GetReference(bits);
            var simd = new Rng4x64(ref r);
            for (; w <= fullEnd - 4; w += 4)
                (Vector256.LoadUnsafe(ref rDst, (nuint)w) ^ simd.NextUInt64PlusPlus()).StoreUnsafe(ref rDst, (nuint)w);
        }
        for (; w < fullEnd; w++)
            bits[w] ^= r.NextUInt64();
        if (fullEnd == last)
            bits[last] ^= r.NextUInt64() & ((1UL << (end & 63)) - 1);
        rng = r;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void FlipHighRate(Span<ulong> bits, int offset, int count, float rate, ref Rng rng)
    {
        Rng r = rng;
        var simd = new Rng8x32(ref r);
        var vCr31 = Vector256.Create((int)Math.Ceiling((double)rate * (1L << 31)));
        int end = offset + count;
        int first = offset >> 6, last = (end - 1) >> 6;
        for (int w = first; w <= last; w++)
        {
            ulong m = RangeMask(w, offset, end);
            bits[w] ^= NextMask64(ref simd, vCr31) & m;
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
        int w = first;
        int loBit = offset & 63;
        if (loBit != 0)
        {
            ulong m = ~0UL << loBit;
            ulong pick = r.NextUInt64();
            ulong mixed = (a[w] & pick) | (b[w] & ~pick);
            child[w] = (child[w] & ~m) | (mixed & m);
            w++;
        }
        int fullEnd = (end & 63) == 0 ? last + 1 : last;
        if (Avx2.IsSupported && fullEnd - w >= MinSimdWords && a.Length >= fullEnd && b.Length >= fullEnd && child.Length >= fullEnd)
        {
            ref ulong ra = ref MemoryMarshal.GetReference(a);
            ref ulong rb = ref MemoryMarshal.GetReference(b);
            ref ulong rc = ref MemoryMarshal.GetReference(child);
            var simd = new Rng4x64(ref r);
            for (; w <= fullEnd - 4; w += 4)
            {
                var pick = simd.NextUInt64PlusPlus();
                var va = Vector256.LoadUnsafe(ref ra, (nuint)w);
                var vb = Vector256.LoadUnsafe(ref rb, (nuint)w);
                Vector256.ConditionalSelect(pick, va, vb).StoreUnsafe(ref rc, (nuint)w);
            }
        }
        for (; w < fullEnd; w++)
        {
            ulong pick = r.NextUInt64();
            child[w] = (a[w] & pick) | (b[w] & ~pick);
        }
        if (fullEnd == last)
        {
            ulong m = (1UL << (end & 63)) - 1;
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
        int end = offset + count;
        int first = offset >> 6, last = (end - 1) >> 6;
        int forcedPos = (uint)forcedIndex < (uint)count ? offset + forcedIndex : -1;
        int forcedWord = forcedPos >= 0 ? forcedPos >> 6 : -1;
        ulong forcedBit = forcedPos >= 0 ? 1UL << (forcedPos & 63) : 0UL;

        if (crossoverRate >= 1f)
        {
            for (int w = first; w <= last; w++)
            {
                ulong m = RangeMask(w, offset, end);
                trial[w] = m == ~0UL ? donor[w] : (trial[w] & ~m) | (donor[w] & m);
            }
            return;
        }
        if (!(crossoverRate > 0f))
        {
            for (int w = first; w <= last; w++)
            {
                ulong m = RangeMask(w, offset, end);
                ulong pick = w == forcedWord ? forcedBit : 0UL;
                ulong blended = (target[w] & ~pick) | (donor[w] & pick);
                trial[w] = m == ~0UL ? blended : (trial[w] & ~m) | (blended & m);
            }
            return;
        }
        if (crossoverRate == 0.5f)
        {
            Rng r50 = rng;
            for (int w = first; w <= last; w++)
            {
                ulong m = RangeMask(w, offset, end);
                ulong pick = r50.NextUInt64();
                if (w == forcedWord) pick |= forcedBit;
                ulong blended = (target[w] & ~pick) | (donor[w] & pick);
                trial[w] = m == ~0UL ? blended : (trial[w] & ~m) | (blended & m);
            }
            rng = r50;
            return;
        }
        if (Avx2.IsSupported && count >= 32)
        {
            BinomialWide(target, donor, trial, offset, count, crossoverRate, forcedWord, forcedBit, ref rng);
            return;
        }
        Rng r = rng;
        ulong crThreshold = Rng.ChanceThreshold(crossoverRate);
        for (int w = first; w <= last; w++)
        {
            ulong rangeMask = RangeMask(w, offset, end);
            int bitStart = Math.Max(offset, w << 6);
            int bitEnd = Math.Min(end, (w + 1) << 6);
            ulong pick = w == forcedWord ? forcedBit : 0UL;
            for (int p = bitStart; p < bitEnd; p++)
            {
                if (r.Chance(crThreshold))
                    pick |= 1UL << (p & 63);
            }
            ulong blended = (target[w] & ~pick) | (donor[w] & pick);
            trial[w] = (trial[w] & ~rangeMask) | (blended & rangeMask);
        }
        rng = r;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void BinomialWide(
        ReadOnlySpan<ulong> target, ReadOnlySpan<ulong> donor, Span<ulong> trial,
        int offset, int count, float crossoverRate, int forcedWord, ulong forcedBit, ref Rng rng)
    {
        Rng r = rng;
        var simd = new Rng8x32(ref r);
        var vCr31 = Vector256.Create((int)Math.Ceiling((double)crossoverRate * (1L << 31)));
        int end = offset + count;
        int first = offset >> 6, last = (end - 1) >> 6;
        for (int w = first; w <= last; w++)
        {
            ulong m = RangeMask(w, offset, end);
            ulong pick = NextMask64(ref simd, vCr31);
            if (w == forcedWord) pick |= forcedBit;
            ulong blended = (target[w] & ~pick) | (donor[w] & pick);
            trial[w] = m == ~0UL ? blended : (trial[w] & ~m) | (blended & m);
        }
        rng = r;
    }

    /// <summary>Builds 64 independent Bernoulli(cr) bits in 8 AVX2 steps using 31-bit integer comparisons.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong NextMask64(ref Rng8x32 simd, Vector256<int> vCr31)
    {
        uint lo = (uint)Avx2.MoveMask(Vector256.LessThan((simd.NextUInt32Plus() >>> 1).AsInt32(), vCr31).AsSingle())
            | ((uint)Avx2.MoveMask(Vector256.LessThan((simd.NextUInt32Plus() >>> 1).AsInt32(), vCr31).AsSingle()) << 8)
            | ((uint)Avx2.MoveMask(Vector256.LessThan((simd.NextUInt32Plus() >>> 1).AsInt32(), vCr31).AsSingle()) << 16)
            | ((uint)Avx2.MoveMask(Vector256.LessThan((simd.NextUInt32Plus() >>> 1).AsInt32(), vCr31).AsSingle()) << 24);
        uint hi = (uint)Avx2.MoveMask(Vector256.LessThan((simd.NextUInt32Plus() >>> 1).AsInt32(), vCr31).AsSingle())
            | ((uint)Avx2.MoveMask(Vector256.LessThan((simd.NextUInt32Plus() >>> 1).AsInt32(), vCr31).AsSingle()) << 8)
            | ((uint)Avx2.MoveMask(Vector256.LessThan((simd.NextUInt32Plus() >>> 1).AsInt32(), vCr31).AsSingle()) << 16)
            | ((uint)Avx2.MoveMask(Vector256.LessThan((simd.NextUInt32Plus() >>> 1).AsInt32(), vCr31).AsSingle()) << 24);
        return lo | ((ulong)hi << 32);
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
