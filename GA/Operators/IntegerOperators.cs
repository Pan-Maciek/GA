using System.Runtime.Intrinsics.X86;

namespace GA;

/// <summary>Built-in operators for integer genes.</summary>
/// <remarks>
/// Works for every unmanaged <see cref="IBinaryInteger{TSelf}"/> (8- to 128-bit, signed or unsigned):
/// values are mapped order-preservingly to <see cref="UInt128"/> keys, so range arithmetic never
/// overflows or truncates, e.g. for <c>ulong.MaxValue</c> or values near <c>long.MaxValue</c>.
/// </remarks>
public static class IntegerOperators
{
    public static void RandomUniform<T>(Span<T> genes, T min, T max, ref Rng rng)
        where T : unmanaged, IBinaryInteger<T>
    {
        Rng r = rng;
        if (Unsafe.SizeOf<T>() <= 8)
        {
            ulong lo64 = ToKey64(min), width64 = Width64(lo64, ToKey64(max));
            for (int i = 0; i < genes.Length; i++)
                genes[i] = FromKey64<T>(lo64 + NextUInt64Range(ref r, width64));
            rng = r;
            return;
        }
        UInt128 lo = ToKey(min), width = Width(lo, ToKey(max));
        for (int i = 0; i < genes.Length; i++)
            genes[i] = FromKey<T>(lo + NextUInt128(ref r, width));
        rng = r;
    }

    public static void RandomReset<T>(Span<T> genes, T min, T max, float rate, ref Rng rng)
        where T : unmanaged, IBinaryInteger<T>
    {
        if (genes.Length >= GeometricSkip.BernoulliThreshold)
        {
            RandomReset(genes, min, max, new GeometricSkip(rate), ref rng);
            return;
        }
        Rng r = rng;
        ulong chance = Rng.ChanceThreshold(rate);
        if (Unsafe.SizeOf<T>() <= 8)
        {
            ulong lo64 = ToKey64(min), width64 = Width64(lo64, ToKey64(max));
            for (int i = 0; i < genes.Length; i++)
                if (r.Chance(chance)) genes[i] = FromKey64<T>(lo64 + NextUInt64Range(ref r, width64));
            rng = r;
            return;
        }
        UInt128 lo = ToKey(min), width = Width(lo, ToKey(max));
        for (int i = 0; i < genes.Length; i++)
            if (r.Chance(chance)) genes[i] = FromKey<T>(lo + NextUInt128(ref r, width));
        rng = r;
    }

    public static void RandomReset<T>(Span<T> genes, T min, T max, GeometricSkip skip, ref Rng rng)
        where T : unmanaged, IBinaryInteger<T>
    {
        if (genes.Length < GeometricSkip.BernoulliThreshold)
        {
            RandomReset(genes, min, max, skip.Rate, ref rng);
            return;
        }
        Rng r = rng;
        if (Unsafe.SizeOf<T>() <= 8)
        {
            ulong lo64 = ToKey64(min), width64 = Width64(lo64, ToKey64(max));
            for (int i = skip.Next(ref r); i < genes.Length; i += 1 + skip.Next(ref r))
                genes[i] = FromKey64<T>(lo64 + NextUInt64Range(ref r, width64));
            rng = r;
            return;
        }
        UInt128 lo = ToKey(min), width = Width(lo, ToKey(max));
        for (int i = skip.Next(ref r); i < genes.Length; i += 1 + skip.Next(ref r))
            genes[i] = FromKey<T>(lo + NextUInt128(ref r, width));
        rng = r;
    }

    /// <summary>Adds a random non-zero step in [-step, step] (step below 1 is treated as 1), clamped to [min, max].</summary>
    public static void Creep<T>(Span<T> genes, T min, T max, int step, float rate, ref Rng rng)
        where T : unmanaged, IBinaryInteger<T>
    {
        if (genes.Length >= GeometricSkip.BernoulliThreshold)
        {
            Creep(genes, min, max, step, new GeometricSkip(rate), ref rng);
            return;
        }
        step = Math.Max(step, 1);
        Rng r = rng;
        ulong chance = Rng.ChanceThreshold(rate);
        if (Unsafe.SizeOf<T>() <= 8)
        {
            ulong lo64 = ToKey64(min), hi64 = ToKey64(max);
            Width64(lo64, hi64);
            for (int i = 0; i < genes.Length; i++)
                if (r.Chance(chance)) CreepOne64(ref genes[i], lo64, hi64, step, ref r);
            rng = r;
            return;
        }
        UInt128 lo = ToKey(min), hi = ToKey(max);
        Width(lo, hi);
        for (int i = 0; i < genes.Length; i++)
            if (r.Chance(chance)) CreepOne(ref genes[i], lo, hi, step, ref r);
        rng = r;
    }

    /// <summary>Adds a random non-zero step in [-step, step] (step below 1 is treated as 1), clamped to [min, max].</summary>
    public static void Creep<T>(Span<T> genes, T min, T max, int step, GeometricSkip skip, ref Rng rng)
        where T : unmanaged, IBinaryInteger<T>
    {
        if (genes.Length < GeometricSkip.BernoulliThreshold)
        {
            Creep(genes, min, max, step, skip.Rate, ref rng);
            return;
        }
        step = Math.Max(step, 1);
        Rng r = rng;
        if (Unsafe.SizeOf<T>() <= 8)
        {
            ulong lo64 = ToKey64(min), hi64 = ToKey64(max);
            Width64(lo64, hi64);
            for (int i = skip.Next(ref r); i < genes.Length; i += 1 + skip.Next(ref r))
                CreepOne64(ref genes[i], lo64, hi64, step, ref r);
            rng = r;
            return;
        }
        UInt128 lo = ToKey(min), hi = ToKey(max);
        Width(lo, hi);
        for (int i = skip.Next(ref r); i < genes.Length; i += 1 + skip.Next(ref r))
            CreepOne(ref genes[i], lo, hi, step, ref r);
        rng = r;
    }

    /// <summary>Mutates one gene for sure: what the span overloads do to each element they pick. For generated code.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void CreepSingle<T>(ref T gene, T min, T max, int step, ref Rng rng)
        where T : unmanaged, IBinaryInteger<T>
    {
        step = Math.Max(step, 1);
        if (Unsafe.SizeOf<T>() <= 8)
        {
            ulong lo64 = ToKey64(min), hi64 = ToKey64(max);
            Width64(lo64, hi64);
            CreepOne64(ref gene, lo64, hi64, step, ref rng);
            return;
        }
        UInt128 lo = ToKey(min), hi = ToKey(max);
        Width(lo, hi);
        CreepOne(ref gene, lo, hi, step, ref rng);
    }

    /// <inheritdoc cref="CreepSingle"/>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void RandomResetSingle<T>(ref T gene, T min, T max, ref Rng rng)
        where T : unmanaged, IBinaryInteger<T>
    {
        if (Unsafe.SizeOf<T>() <= 8)
        {
            ulong lo64 = ToKey64(min), width64 = Width64(lo64, ToKey64(max));
            gene = FromKey64<T>(lo64 + NextUInt64Range(ref rng, width64));
            return;
        }
        UInt128 lo = ToKey(min), width = Width(lo, ToKey(max));
        gene = FromKey<T>(lo + NextUInt128(ref rng, width));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void CreepOne64<T>(ref T gene, ulong lo, ulong hi, int step, ref Rng rng)
        where T : unmanaged, IBinaryInteger<T>
    {
        ulong delta = (ulong)rng.NextInt64(1, step);
        ulong key = Math.Clamp(ToKey64(gene), lo, hi);
        if ((rng.NextUInt64() & 1) != 0)
            key = key - lo < delta ? lo : key - delta;
        else
            key = hi - key < delta ? hi : key + delta;
        gene = FromKey64<T>(key);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void CreepOne<T>(ref T gene, UInt128 lo, UInt128 hi, int step, ref Rng rng)
        where T : unmanaged, IBinaryInteger<T>
    {
        UInt128 delta = (ulong)rng.NextInt64(1, step);
        UInt128 key = UInt128.Clamp(ToKey(gene), lo, hi);
        if ((rng.NextUInt64() & 1) != 0)
            key = key - lo < delta ? lo : key - delta;
        else
            key = hi - key < delta ? hi : key + delta;
        gene = FromKey<T>(key);
    }

    /// <summary>
    /// child = b + round(t·(a − b)) with one random t in [0, 1), in fixed point: t is u/2^32 (u/2^64 for 64- and 128-bit types).
    /// The result stays between the parents.
    /// </summary>
    public static void Arithmetic<T>(ReadOnlySpan<T> a, ReadOnlySpan<T> b, Span<T> child, ref Rng rng)
        where T : unmanaged, IBinaryInteger<T>
    {
        ulong u = rng.NextUInt64();
        if (Unsafe.SizeOf<T>() <= 4)
        {
            // |a − b| < 2^32, so dist·u + 2^31 fits 64 bits and rounds to at most dist. Branchless: the sign of a − b is random.
            ulong u32 = u >> 32;
            int i = 0;
            int len = child.Length;
            if (typeof(T) == typeof(int) && Avx2.IsSupported && len >= 8 && a.Length >= len && b.Length >= len)
            {
                ref int ra = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<T, int>(a));
                ref int rb = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<T, int>(b));
                ref int rc = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<T, int>(child));
                var vu = Vector256.Create(u32).AsUInt32(); // u in the even dwords, which vpmuludq multiplies
                var half = Vector256.Create(1UL << 31);
                for (; i <= len - 8; i += 8)
                {
                    var va = Vector256.LoadUnsafe(ref ra, (nuint)i);
                    var vb = Vector256.LoadUnsafe(ref rb, (nuint)i);
                    var dist = (Avx2.Max(va, vb) - Avx2.Min(va, vb)).AsUInt32(); // |a − b|, exact as unsigned
                    // The high dword of dist·u + 2^31, for even elements and (shifted down) odd ones.
                    var even = (Avx2.Multiply(dist, vu) + half) >>> 32;
                    var odd = Avx2.Multiply((dist.AsUInt64() >>> 32).AsUInt32(), vu) + half;
                    var off = Avx2.Blend(even.AsInt32(), odd.AsInt32(), 0b1010_1010);
                    var neg = Avx2.CompareGreaterThan(vb, va); // all ones where a < b
                    (vb + ((off ^ neg) - neg)).StoreUnsafe(ref rc, (nuint)i);
                }
            }
            for (; i < child.Length; i++)
            {
                long va = IsSigned<T>() ? long.CreateTruncating(a[i]) : (long)ulong.CreateTruncating(a[i]);
                long vb = IsSigned<T>() ? long.CreateTruncating(b[i]) : (long)ulong.CreateTruncating(b[i]);
                long d = va - vb, neg = d >> 63;
                long off = (long)(((ulong)((d ^ neg) - neg) * u32 + (1UL << 31)) >> 32);
                child[i] = T.CreateTruncating(vb + ((off ^ neg) - neg));
            }
            return;
        }
        if (Unsafe.SizeOf<T>() == 8)
        {
            for (int i = 0; i < child.Length; i++)
            {
                ulong ka = ToKey64(a[i]), kb = ToKey64(b[i]);
                ulong neg = 0UL - (ka < kb ? 1UL : 0UL); // branchless: the order of the parents is random
                ulong dist = ((ka - kb) ^ neg) - neg;
                ulong off = Math.BigMul(dist, u, out ulong frac) + (frac >> 63); // round(dist·u / 2^64) ≤ dist
                child[i] = FromKey64<T>(kb + ((off ^ neg) - neg));
            }
            return;
        }
        for (int i = 0; i < child.Length; i++)
        {
            // b + t·(a − b), measured from b towards a in key space.
            UInt128 ka = ToKey(a[i]), kb = ToKey(b[i]);
            UInt128 dist = ka >= kb ? ka - kb : kb - ka;
            // dist·u / 2^64 = upper·u + (lower·u) / 2^64; only the second part has a fraction. Below 2^128, at most dist.
            ulong high = Math.BigMul((ulong)dist, u, out ulong frac);
            UInt128 off = (UInt128)(ulong)(dist >> 64) * u + high + (frac >> 63);
            child[i] = FromKey<T>(ka >= kb ? kb + off : kb - off);
        }
    }

    /// <summary>
    /// Discrete Differential Evolution trial vector with binomial crossover and midpoint boundary repair, rounded to
    /// the nearest integer inside [<paramref name="min"/>, <paramref name="max"/>].
    /// </summary>
    public static void DifferentialTrial<T>(
        ReadOnlySpan<T> target, ReadOnlySpan<T> baseDonor, ReadOnlySpan<T> diffA, ReadOnlySpan<T> diffB,
        Span<T> trial, T min, T max, float scaleFactor, float crossoverRate, bool currentToBase, int forcedIndex, ref Rng rng)
        where T : unmanaged, IBinaryInteger<T>
    {
        Rng r = rng;
        ulong crThreshold = Rng.ChanceThreshold(crossoverRate);
        double f = scaleFactor;
        if (Unsafe.SizeOf<T>() <= 8)
        {
            ulong lo64 = ToKey64(min), width64 = Width64(lo64, ToKey64(max));
            double dWidth = width64;
            for (int i = 0; i < trial.Length; i++)
            {
                if (i == forcedIndex || r.Chance(crThreshold))
                    trial[i] = DifferentialMutant64<T>(target[i], baseDonor[i], diffA[i], diffB[i], lo64, width64, dWidth, f, currentToBase);
                else
                    trial[i] = target[i];
            }
            rng = r;
            return;
        }
        UInt128 lo = ToKey(min), width = Width(lo, ToKey(max));
        double dWidth128 = (double)width;
        for (int i = 0; i < trial.Length; i++)
        {
            if (i == forcedIndex || r.Chance(crThreshold))
                trial[i] = DifferentialMutant128<T>(target[i], baseDonor[i], diffA[i], diffB[i], lo, width, dWidth128, f, currentToBase);
            else
                trial[i] = target[i];
        }
        rng = r;
    }

    /// <summary>Uniform random single integer in [min, max]. For generated code.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static T RandomUniformSingle<T>(T min, T max, ref Rng rng)
        where T : unmanaged, IBinaryInteger<T>
    {
        if (Unsafe.SizeOf<T>() <= 8)
        {
            ulong lo64 = ToKey64(min), width64 = Width64(lo64, ToKey64(max));
            return FromKey64<T>(lo64 + NextUInt64Range(ref rng, width64));
        }
        UInt128 lo = ToKey(min), width = Width(lo, ToKey(max));
        return FromKey<T>(lo + NextUInt128(ref rng, width));
    }

    /// <summary>Single-scalar integer arithmetic crossover. For generated code.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static T ArithmeticSingle<T>(T a, T b, ref Rng rng)
        where T : unmanaged, IBinaryInteger<T>
    {
        ulong u = rng.NextUInt64();
        if (Unsafe.SizeOf<T>() <= 4)
        {
            ulong u32 = u >> 32;
            long va = IsSigned<T>() ? long.CreateTruncating(a) : (long)ulong.CreateTruncating(a);
            long vb = IsSigned<T>() ? long.CreateTruncating(b) : (long)ulong.CreateTruncating(b);
            long d = va - vb, neg = d >> 63;
            long off = (long)(((ulong)((d ^ neg) - neg) * u32 + (1UL << 31)) >> 32);
            return T.CreateTruncating(vb + ((off ^ neg) - neg));
        }
        if (Unsafe.SizeOf<T>() == 8)
        {
            ulong ka = ToKey64(a), kb = ToKey64(b);
            ulong neg = 0UL - (ka < kb ? 1UL : 0UL);
            ulong dist = ((ka - kb) ^ neg) - neg;
            ulong off = Math.BigMul(dist, u, out ulong frac) + (frac >> 63);
            return FromKey64<T>(kb + ((off ^ neg) - neg));
        }
        UInt128 ka128 = ToKey(a), kb128 = ToKey(b);
        UInt128 dist128 = ka128 >= kb128 ? ka128 - kb128 : kb128 - ka128;
        ulong high = Math.BigMul((ulong)dist128, u, out ulong frac128);
        UInt128 off128 = (UInt128)(ulong)(dist128 >> 64) * u + high + (frac128 >> 63);
        return FromKey<T>(ka128 >= kb128 ? kb128 + off128 : kb128 - off128);
    }

    /// <summary>Single-scalar discrete Differential Evolution trial. For generated code.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static T DifferentialTrialSingle<T>(
        T target, T baseDonor, T diffA, T diffB, T min, T max,
        float scaleFactor, float crossoverRate, bool currentToBase, bool force, ref Rng rng)
        where T : unmanaged, IBinaryInteger<T>
        => DifferentialTrialSingle(target, baseDonor, diffA, diffB, min, max, scaleFactor, Rng.ChanceThreshold(crossoverRate), currentToBase, force, ref rng);

    /// <summary>Single-scalar discrete Differential Evolution trial with precomputed crossover threshold. For generated code.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static T DifferentialTrialSingle<T>(
        T target, T baseDonor, T diffA, T diffB, T min, T max,
        float scaleFactor, ulong crThreshold, bool currentToBase, bool force, ref Rng rng)
        where T : unmanaged, IBinaryInteger<T>
    {
        if (!force && !rng.Chance(crThreshold))
            return target;
        if (Unsafe.SizeOf<T>() <= 8)
        {
            ulong lo64 = ToKey64(min), width64 = Width64(lo64, ToKey64(max));
            return DifferentialMutant64<T>(target, baseDonor, diffA, diffB, lo64, width64, width64, scaleFactor, currentToBase);
        }
        UInt128 lo = ToKey(min), width = Width(lo, ToKey(max));
        return DifferentialMutant128<T>(target, baseDonor, diffA, diffB, lo, width, (double)width, scaleFactor, currentToBase);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static T DifferentialMutant64<T>(T target, T baseDonor, T diffA, T diffB, ulong lo, ulong width, double dWidth, double f, bool currentToBase)
        where T : unmanaged, IBinaryInteger<T>
    {
        if (width == 0) return FromKey64<T>(lo);
        ulong kx = ToKey64(target), kb = ToKey64(baseDonor), ka = ToKey64(diffA), kc = ToKey64(diffB);
        double x = kx >= lo ? (double)(kx - lo) : -(double)(lo - kx);
        double b = kb >= lo ? (double)(kb - lo) : -(double)(lo - kb);
        double a = ka >= lo ? (double)(ka - lo) : -(double)(lo - ka);
        double c = kc >= lo ? (double)(kc - lo) : -(double)(lo - kc);
        double v = currentToBase ? x + f * (b - x) + f * (a - c) : b + f * (a - c);
        if (v < 0.0) v = Math.Clamp(x, 0.0, dWidth) * 0.5;
        else if (v > dWidth) v = (dWidth + Math.Clamp(x, 0.0, dWidth)) * 0.5;
        double rounded = Math.Round(v, MidpointRounding.AwayFromZero);
        ulong offset = rounded <= 0.0 ? 0UL : rounded >= dWidth ? width : (ulong)rounded;
        if (offset > width) offset = width;
        return FromKey64<T>(lo + offset);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static T DifferentialMutant128<T>(T target, T baseDonor, T diffA, T diffB, UInt128 lo, UInt128 width, double dWidth, double f, bool currentToBase)
        where T : unmanaged, IBinaryInteger<T>
    {
        if (width == 0) return FromKey<T>(lo);
        UInt128 kx = ToKey(target), kb = ToKey(baseDonor), ka = ToKey(diffA), kc = ToKey(diffB);
        double x = kx >= lo ? (double)(kx - lo) : -(double)(lo - kx);
        double b = kb >= lo ? (double)(kb - lo) : -(double)(lo - kb);
        double a = ka >= lo ? (double)(ka - lo) : -(double)(lo - ka);
        double c = kc >= lo ? (double)(kc - lo) : -(double)(lo - kc);
        double v = currentToBase ? x + f * (b - x) + f * (a - c) : b + f * (a - c);
        if (v < 0.0) v = Math.Clamp(x, 0.0, dWidth) * 0.5;
        else if (v > dWidth) v = (dWidth + Math.Clamp(x, 0.0, dWidth)) * 0.5;
        double rounded = Math.Round(v, MidpointRounding.AwayFromZero);
        UInt128 offset = rounded <= 0.0 ? UInt128.Zero : rounded >= dWidth ? width : (UInt128)rounded;
        if (offset > width) offset = width;
        return FromKey<T>(lo + offset);
    }

    private const ulong SignFlip64 = 1UL << 63;
    private static readonly UInt128 SignFlip = UInt128.One << 127;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsSigned<T>() where T : IBinaryInteger<T> => T.IsNegative(T.AllBitsSet);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong ToKey64<T>(T x) where T : IBinaryInteger<T>
        => IsSigned<T>() ? (ulong)long.CreateTruncating(x) ^ SignFlip64 : ulong.CreateTruncating(x);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static T FromKey64<T>(ulong key) where T : IBinaryInteger<T>
        => IsSigned<T>() ? T.CreateTruncating((long)(key ^ SignFlip64)) : T.CreateTruncating(key);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong Width64(ulong lo, ulong hi)
    {
        if (hi < lo) ThrowInvalidRange();
        return hi - lo;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong NextUInt64Range(ref Rng rng, ulong width)
        => width == ulong.MaxValue ? rng.NextUInt64() : Math.BigMul(rng.NextUInt64(), width + 1, out _);

    /// <summary>Order-preserving map to an unsigned 128-bit key (offset binary for signed types).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static UInt128 ToKey<T>(T x) where T : IBinaryInteger<T>
        => IsSigned<T>() ? (UInt128)Int128.CreateTruncating(x) ^ SignFlip : UInt128.CreateTruncating(x);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static T FromKey<T>(UInt128 key) where T : IBinaryInteger<T>
        => IsSigned<T>() ? T.CreateTruncating((Int128)(key ^ SignFlip)) : T.CreateTruncating(key);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static UInt128 Width(UInt128 lo, UInt128 hi)
    {
        if (hi < lo) ThrowInvalidRange();
        return hi - lo;
    }

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowInvalidRange() => throw new ArgumentOutOfRangeException("max", "max must not be less than min.");

    /// <summary>Uniform in [0, width] (both inclusive).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static UInt128 NextUInt128(ref Rng rng, UInt128 width)
    {
        if (width <= ulong.MaxValue) return NextUInt64Range(ref rng, (ulong)width);
        // Only reachable for 128-bit element types: rejection sampling on the smallest covering mask.
        UInt128 mask = UInt128.MaxValue >> (int)UInt128.LeadingZeroCount(width);
        while (true)
        {
            UInt128 r = new UInt128(rng.NextUInt64(), rng.NextUInt64()) & mask;
            if (r <= width) return r;
        }
    }
}
