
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
        UInt128 lo = ToKey(min), width = Width(lo, ToKey(max));
        for (int i = 0; i < genes.Length; i++)
            genes[i] = FromKey<T>(lo + NextUInt128(ref rng, width));
    }

    public static void RandomReset<T>(Span<T> genes, T min, T max, float rate, ref Rng rng)
        where T : unmanaged, IBinaryInteger<T>
    {
        if (genes.Length < GeometricSkip.BernoulliThreshold)
        {
            UInt128 lo = ToKey(min), width = Width(lo, ToKey(max));
            for (int i = 0; i < genes.Length; i++)
                if (rng.NextDouble() < rate) genes[i] = FromKey<T>(lo + NextUInt128(ref rng, width));
            return;
        }
        RandomReset(genes, min, max, new GeometricSkip(rate), ref rng);
    }

    public static void RandomReset<T>(Span<T> genes, T min, T max, GeometricSkip skip, ref Rng rng)
        where T : unmanaged, IBinaryInteger<T>
    {
        UInt128 lo = ToKey(min), width = Width(lo, ToKey(max));
        if (genes.Length < GeometricSkip.BernoulliThreshold)
        {
            float rate = skip.Rate;
            for (int i = 0; i < genes.Length; i++)
                if (rng.NextDouble() < rate) genes[i] = FromKey<T>(lo + NextUInt128(ref rng, width));
            return;
        }
        for (int i = skip.Next(ref rng); i < genes.Length; i += 1 + skip.Next(ref rng))
            genes[i] = FromKey<T>(lo + NextUInt128(ref rng, width));
    }

    /// <summary>Adds a random non-zero step in [-step, step] (step below 1 is treated as 1), clamped to [min, max].</summary>
    public static void Creep<T>(Span<T> genes, T min, T max, int step, float rate, ref Rng rng)
        where T : unmanaged, IBinaryInteger<T>
    {
        if (genes.Length < GeometricSkip.BernoulliThreshold)
        {
            UInt128 lo = ToKey(min), hi = ToKey(max);
            Width(lo, hi);
            step = Math.Max(step, 1);
            for (int i = 0; i < genes.Length; i++)
                if (rng.NextDouble() < rate) CreepOne(ref genes[i], lo, hi, step, ref rng);
            return;
        }
        Creep(genes, min, max, step, new GeometricSkip(rate), ref rng);
    }

    /// <summary>Adds a random non-zero step in [-step, step] (step below 1 is treated as 1), clamped to [min, max].</summary>
    public static void Creep<T>(Span<T> genes, T min, T max, int step, GeometricSkip skip, ref Rng rng)
        where T : unmanaged, IBinaryInteger<T>
    {
        UInt128 lo = ToKey(min), hi = ToKey(max);
        Width(lo, hi);
        step = Math.Max(step, 1);
        if (genes.Length < GeometricSkip.BernoulliThreshold)
        {
            float rate = skip.Rate;
            for (int i = 0; i < genes.Length; i++)
                if (rng.NextDouble() < rate) CreepOne(ref genes[i], lo, hi, step, ref rng);
            return;
        }
        for (int i = skip.Next(ref rng); i < genes.Length; i += 1 + skip.Next(ref rng))
            CreepOne(ref genes[i], lo, hi, step, ref rng);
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

    /// <summary>child = round(t*a + (1-t)*b) with one random t; the result stays between the parents.</summary>
    public static void Arithmetic<T>(ReadOnlySpan<T> a, ReadOnlySpan<T> b, Span<T> child, ref Rng rng)
        where T : unmanaged, IBinaryInteger<T>
    {
        double t = rng.NextDouble();
        for (int i = 0; i < child.Length; i++)
        {
            // b + t * (a - b), measured from b towards a in key space.
            UInt128 ka = ToKey(a[i]), kb = ToKey(b[i]);
            UInt128 dist = ka >= kb ? ka - kb : kb - ka;
            double scaled = Math.Round((double)dist * t);
            UInt128 off = scaled >= (double)dist ? dist : (UInt128)scaled; // double rounding may overshoot
            child[i] = FromKey<T>(ka >= kb ? kb + off : kb - off);
        }
    }

    private static readonly UInt128 SignFlip = UInt128.One << 127;

    private static bool IsSigned<T>() where T : IBinaryInteger<T> => T.IsNegative(T.AllBitsSet);

    /// <summary>Order-preserving map to an unsigned 128-bit key (offset binary for signed types).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static UInt128 ToKey<T>(T x) where T : IBinaryInteger<T>
        => IsSigned<T>() ? (UInt128)Int128.CreateTruncating(x) ^ SignFlip : UInt128.CreateTruncating(x);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static T FromKey<T>(UInt128 key) where T : IBinaryInteger<T>
        => IsSigned<T>() ? T.CreateTruncating((Int128)(key ^ SignFlip)) : T.CreateTruncating(key);

    private static UInt128 Width(UInt128 lo, UInt128 hi)
    {
        if (hi < lo) throw new ArgumentOutOfRangeException("max", "max must not be less than min.");
        return hi - lo;
    }

    /// <summary>Uniform in [0, width] (both inclusive).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static UInt128 NextUInt128(ref Rng rng, UInt128 width)
    {
        if (width <= ulong.MaxValue)
        {
            ulong w = (ulong)width;
            if (w == ulong.MaxValue) return rng.NextUInt64();
            return Math.BigMul(rng.NextUInt64(), w + 1, out _);
        }
        // Only reachable for 128-bit element types: rejection sampling on the smallest covering mask.
        UInt128 mask = UInt128.MaxValue >> (int)UInt128.LeadingZeroCount(width);
        while (true)
        {
            UInt128 r = new UInt128(rng.NextUInt64(), rng.NextUInt64()) & mask;
            if (r <= width) return r;
        }
    }
}
