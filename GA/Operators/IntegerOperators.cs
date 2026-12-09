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

    /// <summary>child = round(t*a + (1-t)*b) with one random t; the result stays between the parents.</summary>
    public static void Arithmetic<T>(ReadOnlySpan<T> a, ReadOnlySpan<T> b, Span<T> child, ref Rng rng)
        where T : unmanaged, IBinaryInteger<T>
    {
        double t = rng.NextDouble();
        if (Unsafe.SizeOf<T>() <= 4)
        {
            // Every 8-, 16- and 32-bit integer difference fits losslessly in IEEE-754 double's 53-bit significand.
            int i = 0;
            if (typeof(T) == typeof(int) && Avx.IsSupported && child.Length >= 4)
            {
                ReadOnlySpan<int> ia = MemoryMarshal.Cast<T, int>(a), ib = MemoryMarshal.Cast<T, int>(b);
                Span<int> ic = MemoryMarshal.Cast<T, int>(child);
                var vt = Vector256.Create(t);
                for (; i <= ic.Length - 4; i += 4)
                {
                    var va = Avx.ConvertToVector256Double(Vector128.Create(ia.Slice(i, 4)));
                    var vb = Avx.ConvertToVector256Double(Vector128.Create(ib.Slice(i, 4)));
                    var vr = vb + Vector256.Round((va - vb) * vt);
                    Avx.ConvertToVector128Int32WithTruncation(vr).CopyTo(ic.Slice(i, 4)); // already integral and between the parents
                }
            }
            for (; i < child.Length; i++)
            {
                long va = IsSigned<T>() ? long.CreateTruncating(a[i]) : (long)ulong.CreateTruncating(a[i]);
                long vb = IsSigned<T>() ? long.CreateTruncating(b[i]) : (long)ulong.CreateTruncating(b[i]);
                long res = vb + (long)Math.Round((va - vb) * t);
                child[i] = T.CreateTruncating(res);
            }
            return;
        }
        if (Unsafe.SizeOf<T>() == 8)
        {
            for (int i = 0; i < child.Length; i++)
            {
                ulong ka = ToKey64(a[i]), kb = ToKey64(b[i]);
                ulong dist = ka >= kb ? ka - kb : kb - ka;
                double scaled = Math.Round((double)dist * t);
                ulong off = scaled >= (double)dist ? dist : (ulong)scaled;
                child[i] = FromKey64<T>(ka >= kb ? kb + off : kb - off);
            }
            return;
        }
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

    private static ulong Width64(ulong lo, ulong hi)
    {
        if (hi < lo) throw new ArgumentOutOfRangeException("max", "max must not be less than min.");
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

    private static UInt128 Width(UInt128 lo, UInt128 hi)
    {
        if (hi < lo) throw new ArgumentOutOfRangeException("max", "max must not be less than min.");
        return hi - lo;
    }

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
