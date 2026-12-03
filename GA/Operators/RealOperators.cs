
namespace GA;

/// <summary>Built-in operators for real-valued genes (float, double).</summary>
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

    /// <summary>Polynomial mutation with distribution index eta, scaled to the distance from the bounds (as in NSGA-II).</summary>
    public static void Polynomial<T>(Span<T> genes, T min, T max, T eta, float rate, ref Rng rng)
        where T : unmanaged, IBinaryFloatingPointIeee754<T>
    {
        if (genes.Length < GeometricSkip.BernoulliThreshold)
        {
            double power = double.CreateTruncating(eta) + 1.0;
            for (int i = 0; i < genes.Length; i++)
                if (rng.NextDouble() < rate) PolynomialOne(ref genes[i], min, max, power, ref rng);
            return;
        }
        Polynomial(genes, min, max, eta, new GeometricSkip(rate), ref rng);
    }

    /// <inheritdoc cref="Polynomial{T}(Span{T}, T, T, T, float, ref Rng)"/>
    public static void Polynomial<T>(Span<T> genes, T min, T max, T eta, GeometricSkip skip, ref Rng rng)
        where T : unmanaged, IBinaryFloatingPointIeee754<T>
    {
        double power = double.CreateTruncating(eta) + 1.0;
        if (genes.Length < GeometricSkip.BernoulliThreshold)
        {
            float rate = skip.Rate;
            for (int i = 0; i < genes.Length; i++)
                if (rng.NextDouble() < rate) PolynomialOne(ref genes[i], min, max, power, ref rng);
            return;
        }
        for (int i = skip.Next(ref rng); i < genes.Length; i += 1 + skip.Next(ref rng))
            PolynomialOne(ref genes[i], min, max, power, ref rng);
    }

    private static void PolynomialOne<T>(ref T gene, T min, T max, double power, ref Rng rng)
        where T : unmanaged, IBinaryFloatingPointIeee754<T>
    {
        double u = rng.NextDouble();
        double lo = double.CreateTruncating(min), hi = double.CreateTruncating(max);
        double half = hi * 0.5 - lo * 0.5; // half the width, which cannot overflow
        if (!(half > 0)) return;
        double x = double.CreateTruncating(Clamp(gene, min, max));
        // The share of the domain on the side the value moves to; the step never exceeds it.
        bool down = u < 0.5;
        double room = (down ? x * 0.5 - lo * 0.5 : hi * 0.5 - x * 0.5) / half;
        double t = down ? 2.0 * u : 2.0 * (1.0 - u); // uniform in (0, 1]; 1 is no step, 0 the whole room
        double step = 1.0 - Math.Pow(t + (1.0 - t) * Math.Pow(1.0 - room, power), 1.0 / power);
        // Two half steps: their sum may exceed the range of double, the running value does not.
        double move = (down ? -step : step) * half;
        gene = ToDomain(x + move + move, min, max);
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
