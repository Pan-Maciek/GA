using System.Numerics;
using System.Runtime.CompilerServices;

namespace GA;

/// <summary>Built-in operators for real-valued lanes (float, double).</summary>
/// <remarks>
/// Range arithmetic is done in <see cref="double"/> and written in a form that cannot overflow
/// for finite bounds, so domains such as [-3e38f, 3e38f] or [-double.MaxValue, double.MaxValue]
/// never produce infinities or NaN. Every result is clamped to [min, max].
/// </remarks>
public static class RealOperators
{
    public static void RandomUniform<T>(Span<T> genes, T min, T max, ref Rng rng)
        where T : unmanaged, IBinaryFloatingPointIeee754<T>
    {
        double lo = double.CreateTruncating(min), hi = double.CreateTruncating(max);
        Rng r = rng; // see Blend
        for (int i = 0; i < genes.Length; i++)
            genes[i] = ToDomain(Lerp(lo, hi, r.NextDouble()), min, max);
        rng = r;
    }

    public static void Gaussian<T>(Span<T> genes, T min, T max, T sigma, float rate, ref Rng rng)
        where T : unmanaged, IBinaryFloatingPointIeee754<T>
    {
        if (genes.Length < GeometricSkip.BernoulliThreshold)
        {
            double lo = double.CreateTruncating(min), hi = double.CreateTruncating(max);
            double halfScale = double.CreateTruncating(sigma) * (hi * 0.5 - lo * 0.5);
            for (int i = 0; i < genes.Length; i++)
                if (rng.NextDouble() < rate) GaussianOne(ref genes[i], min, max, halfScale, ref rng);
            return;
        }
        Gaussian(genes, min, max, sigma, new GeometricSkip(rate), ref rng);
    }

    public static void Gaussian<T>(Span<T> genes, T min, T max, T sigma, GeometricSkip skip, ref Rng rng)
        where T : unmanaged, IBinaryFloatingPointIeee754<T>
    {
        // sigma * (max - min), kept as sigma * half-width * 2 so the width itself never overflows.
        double lo = double.CreateTruncating(min), hi = double.CreateTruncating(max);
        double halfScale = double.CreateTruncating(sigma) * (hi * 0.5 - lo * 0.5);
        if (genes.Length < GeometricSkip.BernoulliThreshold)
        {
            float rate = skip.Rate;
            for (int i = 0; i < genes.Length; i++)
                if (rng.NextDouble() < rate) GaussianOne(ref genes[i], min, max, halfScale, ref rng);
            return;
        }
        for (int i = skip.Next(ref rng); i < genes.Length; i += 1 + skip.Next(ref rng))
            GaussianOne(ref genes[i], min, max, halfScale, ref rng);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void GaussianOne<T>(ref T gene, T min, T max, double halfScale, ref Rng rng)
        where T : unmanaged, IBinaryFloatingPointIeee754<T>
    {
        double step = halfScale * rng.NextGaussian();
        if (step == 0) return; // also avoids Inf * 0 for degenerate scales
        gene = ToDomain(double.CreateTruncating(gene) + step * 2.0, min, max);
    }

    public static void RandomReset<T>(Span<T> genes, T min, T max, float rate, ref Rng rng)
        where T : unmanaged, IBinaryFloatingPointIeee754<T>
    {
        if (genes.Length < GeometricSkip.BernoulliThreshold)
        {
            double lo = double.CreateTruncating(min), hi = double.CreateTruncating(max);
            for (int i = 0; i < genes.Length; i++)
                if (rng.NextDouble() < rate) genes[i] = ToDomain(Lerp(lo, hi, rng.NextDouble()), min, max);
            return;
        }
        RandomReset(genes, min, max, new GeometricSkip(rate), ref rng);
    }

    public static void RandomReset<T>(Span<T> genes, T min, T max, GeometricSkip skip, ref Rng rng)
        where T : unmanaged, IBinaryFloatingPointIeee754<T>
    {
        double lo = double.CreateTruncating(min), hi = double.CreateTruncating(max);
        if (genes.Length < GeometricSkip.BernoulliThreshold)
        {
            float rate = skip.Rate;
            for (int i = 0; i < genes.Length; i++)
                if (rng.NextDouble() < rate) genes[i] = ToDomain(Lerp(lo, hi, rng.NextDouble()), min, max);
            return;
        }
        for (int i = skip.Next(ref rng); i < genes.Length; i += 1 + skip.Next(ref rng))
            genes[i] = ToDomain(Lerp(lo, hi, rng.NextDouble()), min, max);
    }

    /// <summary>child = t*a + (1-t)*b with one random t; the result stays between the parents.</summary>
    public static void Arithmetic<T>(ReadOnlySpan<T> a, ReadOnlySpan<T> b, Span<T> child, ref Rng rng)
        where T : unmanaged, IBinaryFloatingPointIeee754<T>
    {
        T t = T.CreateTruncating(rng.NextDouble());
        T s = T.One - t;
        for (int i = 0; i < child.Length; i++)
        {
            T x = a[i], y = b[i];
            child[i] = Clamp(t * x + s * y, T.Min(x, y), T.Max(x, y));
        }
    }

    /// <summary>BLX-alpha.</summary>
    public static void Blend<T>(ReadOnlySpan<T> a, ReadOnlySpan<T> b, Span<T> child, T min, T max, T alpha, ref Rng rng)
        where T : unmanaged, IBinaryFloatingPointIeee754<T>
    {
        double al = double.CreateTruncating(alpha);
        Rng r = rng; // a local copy stays in registers; through the ref every draw is a chain of stores and reloads
        for (int i = 0; i < child.Length; i++)
        {
            double x = double.CreateTruncating(a[i]), y = double.CreateTruncating(b[i]);
            // Native min/max are one instruction each. The operand order makes a NaN in either parent reach lo or hi,
            // so it propagates like Math.Min/Max would; only the sign of a zero can differ.
            double lo = double.MinNative(x, y), hi = double.MaxNative(y, x);
            // Uniform on [lo - alpha*w, hi + alpha*w], expressed as a position relative to [lo, hi].
            double t = r.NextDouble() * (1.0 + 2.0 * al) - al;
            child[i] = ToDomain(Lerp(lo, hi, t), min, max);
        }
        rng = r;
    }

    /// <summary>Simulated binary crossover (one child, randomly one of the SBX pair per gene).</summary>
    public static void Sbx<T>(ReadOnlySpan<T> a, ReadOnlySpan<T> b, Span<T> child, T min, T max, T eta, ref Rng rng)
        where T : unmanaged, IBinaryFloatingPointIeee754<T>
    {
        double exponent = 1.0 / (double.CreateTruncating(eta) + 1.0);
        Rng r = rng; // see Blend
        for (int i = 0; i < child.Length; i++)
        {
            T va = a[i], vb = b[i];
            if (va == vb)
            {
                child[i] = Clamp(va, min, max);
                continue;
            }
            // Bits [11..63] give a uniform double in [0, 1); disjoint bit 0 picks between the SBX pair.
            ulong raw = r.NextUInt64();
            double u = (long)(raw >> 11) * (1.0 / (1UL << 53));
            double beta = u <= 0.5
                ? Math.Pow(2.0 * u, exponent)
                : Math.Pow(1.0 / (2.0 * (1.0 - u)), exponent);
            if ((raw & 1) != 0) beta = -beta;
            double x = double.CreateTruncating(va), y = double.CreateTruncating(vb);
            // 0.5 * ((1 + beta) * x + (1 - beta) * y), rearranged so it cannot overflow to Inf - Inf.
            double mid = x * 0.5 + y * 0.5, halfDiff = x * 0.5 - y * 0.5;
            child[i] = ToDomain(halfDiff == 0 ? mid : mid + beta * halfDiff, min, max);
        }
        rng = r;
    }

    /// <summary>
    /// lo + (hi - lo) * t without overflow: when the width is not representable the two-term
    /// form is used (then lo &lt; 0 &lt; hi, so neither term can be an infinity of opposite sign).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static double Lerp(double lo, double hi, double t)
    {
        double width = hi - lo;
        return double.IsFinite(width) ? lo + width * t : lo * (1.0 - t) + hi * t;
    }

    /// <summary>Rounds to <typeparamref name="T"/> and clamps to [min, max] (absorbs 1-ULP overshoot).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static T ToDomain<T>(double x, T min, T max)
        where T : unmanaged, IBinaryFloatingPointIeee754<T>
        => Clamp(T.CreateTruncating(x), min, max);

    /// <summary>Clamp that does not throw when min &gt; max (min wins).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static T Clamp<T>(T x, T min, T max)
        where T : unmanaged, IBinaryFloatingPointIeee754<T>
        => T.Max(T.Min(x, max), min);
}

/// <summary>Built-in operators for integer lanes.</summary>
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

/// <summary>Type-agnostic crossover operators that only move values around.</summary>
/// <remarks>
/// All of them are alias-safe: <c>child</c> may be the same memory as <c>a</c> or <c>b</c>.
/// </remarks>
public static class CrossoverOperators
{
    public static void Uniform<T>(ReadOnlySpan<T> a, ReadOnlySpan<T> b, Span<T> child, ref Rng rng)
        where T : unmanaged
    {
        int i = 0;
        while (i < child.Length)
        {
            ulong mask = rng.NextUInt64();
            int end = Math.Min(child.Length, i + 64);
            for (; i < end; i++, mask >>= 1)
                child[i] = (mask & 1) != 0 ? a[i] : b[i];
        }
    }

    public static void SinglePoint<T>(ReadOnlySpan<T> a, ReadOnlySpan<T> b, Span<T> child, ref Rng rng)
        where T : unmanaged
    {
        int n = child.Length;
        int cut = rng.NextInt(n + 1);
        // Each region of child is read from the same indices of one parent only.
        a[..cut].CopyTo(child[..cut]);
        b[cut..n].CopyTo(child[cut..]);
    }

    public static void TwoPoint<T>(ReadOnlySpan<T> a, ReadOnlySpan<T> b, Span<T> child, ref Rng rng)
        where T : unmanaged
    {
        int n = child.Length;
        int p = rng.NextInt(n + 1), q = rng.NextInt(n + 1);
        if (p > q) (p, q) = (q, p);
        a[..p].CopyTo(child[..p]);
        b[p..q].CopyTo(child[p..q]);
        a[q..n].CopyTo(child[q..]);
    }
}
