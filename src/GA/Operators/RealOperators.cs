using System.Numerics;
using System.Runtime.CompilerServices;

namespace GA;

/// <summary>Built-in operators for real-valued lanes (float, double).</summary>
public static class RealOperators
{
    public static void RandomUniform<T>(Span<T> genes, T min, T max, ref Rng rng)
        where T : unmanaged, IBinaryFloatingPointIeee754<T>
    {
        T width = max - min;
        for (int i = 0; i < genes.Length; i++)
            genes[i] = min + width * T.CreateTruncating(rng.NextDouble());
    }

    public static void Gaussian<T>(Span<T> genes, T min, T max, T sigma, float rate, ref Rng rng)
        where T : unmanaged, IBinaryFloatingPointIeee754<T>
    {
        T scale = sigma * (max - min);
        var skip = new GeometricSkip(rate);
        for (int i = skip.Next(ref rng); i < genes.Length; i += 1 + skip.Next(ref rng))
            genes[i] = T.Clamp(genes[i] + scale * T.CreateTruncating(rng.NextGaussian()), min, max);
    }

    public static void RandomReset<T>(Span<T> genes, T min, T max, float rate, ref Rng rng)
        where T : unmanaged, IBinaryFloatingPointIeee754<T>
    {
        T width = max - min;
        var skip = new GeometricSkip(rate);
        for (int i = skip.Next(ref rng); i < genes.Length; i += 1 + skip.Next(ref rng))
            genes[i] = min + width * T.CreateTruncating(rng.NextDouble());
    }

    public static void Arithmetic<T>(ReadOnlySpan<T> a, ReadOnlySpan<T> b, Span<T> child, ref Rng rng)
        where T : unmanaged, IBinaryFloatingPointIeee754<T>
    {
        T t = T.CreateTruncating(rng.NextDouble());
        T s = T.One - t;
        for (int i = 0; i < child.Length; i++)
            child[i] = t * a[i] + s * b[i];
    }

    /// <summary>BLX-alpha.</summary>
    public static void Blend<T>(ReadOnlySpan<T> a, ReadOnlySpan<T> b, Span<T> child, T min, T max, T alpha, ref Rng rng)
        where T : unmanaged, IBinaryFloatingPointIeee754<T>
    {
        for (int i = 0; i < child.Length; i++)
        {
            T lo = T.Min(a[i], b[i]);
            T hi = T.Max(a[i], b[i]);
            T ext = alpha * (hi - lo);
            lo -= ext;
            T width = hi + ext - lo;
            child[i] = T.Clamp(lo + width * T.CreateTruncating(rng.NextDouble()), min, max);
        }
    }

    /// <summary>Simulated binary crossover (one child, randomly one of the SBX pair per gene).</summary>
    public static void Sbx<T>(ReadOnlySpan<T> a, ReadOnlySpan<T> b, Span<T> child, T min, T max, T eta, ref Rng rng)
        where T : unmanaged, IBinaryFloatingPointIeee754<T>
    {
        double exponent = 1.0 / (double.CreateTruncating(eta) + 1.0);
        for (int i = 0; i < child.Length; i++)
        {
            double u = rng.NextDouble();
            double beta = u <= 0.5
                ? Math.Pow(2.0 * u, exponent)
                : Math.Pow(1.0 / (2.0 * (1.0 - u)), exponent);
            if ((rng.NextUInt64() & 1) != 0) beta = -beta;
            double x = 0.5 * ((1.0 + beta) * double.CreateTruncating(a[i]) + (1.0 - beta) * double.CreateTruncating(b[i]));
            child[i] = T.Clamp(T.CreateTruncating(x), min, max);
        }
    }
}

/// <summary>Built-in operators for integer lanes.</summary>
public static class IntegerOperators
{
    public static void RandomUniform<T>(Span<T> genes, T min, T max, ref Rng rng)
        where T : unmanaged, IBinaryInteger<T>
    {
        long lo = long.CreateTruncating(min), hi = long.CreateTruncating(max);
        for (int i = 0; i < genes.Length; i++)
            genes[i] = T.CreateTruncating(rng.NextInt64(lo, hi));
    }

    public static void RandomReset<T>(Span<T> genes, T min, T max, float rate, ref Rng rng)
        where T : unmanaged, IBinaryInteger<T>
    {
        long lo = long.CreateTruncating(min), hi = long.CreateTruncating(max);
        var skip = new GeometricSkip(rate);
        for (int i = skip.Next(ref rng); i < genes.Length; i += 1 + skip.Next(ref rng))
            genes[i] = T.CreateTruncating(rng.NextInt64(lo, hi));
    }

    public static void Creep<T>(Span<T> genes, T min, T max, int step, float rate, ref Rng rng)
        where T : unmanaged, IBinaryInteger<T>
    {
        long lo = long.CreateTruncating(min), hi = long.CreateTruncating(max);
        var skip = new GeometricSkip(rate);
        for (int i = skip.Next(ref rng); i < genes.Length; i += 1 + skip.Next(ref rng))
        {
            long delta = rng.NextInt64(1, step);
            if ((rng.NextUInt64() & 1) != 0) delta = -delta;
            genes[i] = T.CreateTruncating(Math.Clamp(long.CreateTruncating(genes[i]) + delta, lo, hi));
        }
    }

    public static void Arithmetic<T>(ReadOnlySpan<T> a, ReadOnlySpan<T> b, Span<T> child, ref Rng rng)
        where T : unmanaged, IBinaryInteger<T>
    {
        double t = rng.NextDouble();
        for (int i = 0; i < child.Length; i++)
        {
            double x = t * double.CreateTruncating(a[i]) + (1.0 - t) * double.CreateTruncating(b[i]);
            child[i] = T.CreateTruncating(Math.Round(x));
        }
    }
}

/// <summary>Type-agnostic crossover operators that only move values around.</summary>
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
        int cut = rng.NextInt(child.Length + 1);
        a[..cut].CopyTo(child);
        b[cut..].CopyTo(child[cut..]);
    }

    public static void TwoPoint<T>(ReadOnlySpan<T> a, ReadOnlySpan<T> b, Span<T> child, ref Rng rng)
        where T : unmanaged
    {
        int p = rng.NextInt(child.Length + 1), q = rng.NextInt(child.Length + 1);
        if (p > q) (p, q) = (q, p);
        a.CopyTo(child);
        b[p..q].CopyTo(child[p..q]);
    }
}
