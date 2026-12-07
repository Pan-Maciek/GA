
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
        double width = hi - lo;
        Rng r = rng;
        int i = 0;
        if (double.IsFinite(width))
        {
            if (Vector256.IsHardwareAccelerated && genes.Length >= 8)
            {
                if (typeof(T) == typeof(float) && float.IsFinite((float)width))
                {
                    Span<float> dst = MemoryMarshal.CreateSpan(ref Unsafe.As<T, float>(ref MemoryMarshal.GetReference(genes)), genes.Length);
                    float fMin = (float)lo, fMax = (float)hi, fWidth = (float)width;
                    var vMin = Vector256.Create(fMin);
                    var vMax = Vector256.Create(fMax);
                    var vWidth = Vector256.Create(fWidth);
                    var vExp = Vector256.Create(0x3F80_0000u);
                    var vOne = Vector256<float>.One;
                    for (; i <= dst.Length - 8; i += 8)
                    {
                        var raw = Vector256.Create(r.NextUInt64(), r.NextUInt64(), r.NextUInt64(), r.NextUInt64()).AsUInt32();
                        var u = ((raw >>> 9) | vExp).AsSingle() - vOne;
                        Vector256.Max(vMin, Vector256.Min(vMax, vMin + vWidth * u)).CopyTo(dst.Slice(i, 8));
                    }
                }
                else if (typeof(T) == typeof(double))
                {
                    Span<double> dst = MemoryMarshal.CreateSpan(ref Unsafe.As<T, double>(ref MemoryMarshal.GetReference(genes)), genes.Length);
                    var vMin = Vector256.Create(lo);
                    var vMax = Vector256.Create(hi);
                    var vWidth = Vector256.Create(width);
                    var vExp = Vector256.Create(0x3FF0_0000_0000_0000UL);
                    var vOne = Vector256<double>.One;
                    for (; i <= dst.Length - 4; i += 4)
                    {
                        var raw = Vector256.Create(r.NextUInt64(), r.NextUInt64(), r.NextUInt64(), r.NextUInt64());
                        var u = ((raw >>> 12) | vExp).AsDouble() - vOne;
                        Vector256.Max(vMin, Vector256.Min(vMax, vMin + vWidth * u)).CopyTo(dst.Slice(i, 4));
                    }
                }
            }
            for (; i < genes.Length; i++)
                genes[i] = ToDomain(lo + width * r.NextDouble(), min, max);
            rng = r;
            return;
        }
        for (; i < genes.Length; i++)
        {
            double t = r.NextDouble();
            genes[i] = ToDomain(lo * (1.0 - t) + hi * t, min, max);
        }
        rng = r;
    }

    public static void Gaussian<T>(Span<T> genes, T min, T max, T sigma, float rate, ref Rng rng)
        where T : unmanaged, IBinaryFloatingPointIeee754<T>
    {
        if (genes.Length >= GeometricSkip.BernoulliThreshold)
        {
            Gaussian(genes, min, max, sigma, new GeometricSkip(rate), ref rng);
            return;
        }
        double lo = double.CreateTruncating(min), hi = double.CreateTruncating(max);
        double halfScale = double.CreateTruncating(sigma) * (hi * 0.5 - lo * 0.5);
        for (int i = 0; i < genes.Length; i++)
            if (rng.NextDouble() < rate) GaussianOne(ref genes[i], min, max, halfScale, ref rng);
    }

    public static void Gaussian<T>(Span<T> genes, T min, T max, T sigma, GeometricSkip skip, ref Rng rng)
        where T : unmanaged, IBinaryFloatingPointIeee754<T>
    {
        if (genes.Length < GeometricSkip.BernoulliThreshold)
        {
            Gaussian(genes, min, max, sigma, skip.Rate, ref rng);
            return;
        }
        // sigma * (max - min), kept as sigma * half-width * 2 so the width itself never overflows.
        double lo = double.CreateTruncating(min), hi = double.CreateTruncating(max);
        double halfScale = double.CreateTruncating(sigma) * (hi * 0.5 - lo * 0.5);
        Rng r = rng;
        for (int i = skip.Next(ref r); i < genes.Length; i += 1 + skip.Next(ref r))
            GaussianOne(ref genes[i], min, max, halfScale, ref r);
        rng = r;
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
        if (genes.Length >= GeometricSkip.BernoulliThreshold)
        {
            Polynomial(genes, min, max, eta, new GeometricSkip(rate), ref rng);
            return;
        }
        double power = double.CreateTruncating(eta) + 1.0;
        Rng r = rng;
        for (int i = 0; i < genes.Length; i++)
            if (r.NextDouble() < rate) PolynomialOne(ref genes[i], min, max, power, ref r);
        rng = r;
    }

    /// <inheritdoc cref="Polynomial{T}(Span{T}, T, T, T, float, ref Rng)"/>
    public static void Polynomial<T>(Span<T> genes, T min, T max, T eta, GeometricSkip skip, ref Rng rng)
        where T : unmanaged, IBinaryFloatingPointIeee754<T>
    {
        if (genes.Length < GeometricSkip.BernoulliThreshold)
        {
            Polynomial(genes, min, max, eta, skip.Rate, ref rng);
            return;
        }
        double power = double.CreateTruncating(eta) + 1.0;
        Rng r = rng;
        for (int i = skip.Next(ref r); i < genes.Length; i += 1 + skip.Next(ref r))
            PolynomialOne(ref genes[i], min, max, power, ref r);
        rng = r;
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
        if (genes.Length >= GeometricSkip.BernoulliThreshold)
        {
            RandomReset(genes, min, max, new GeometricSkip(rate), ref rng);
            return;
        }
        double lo = double.CreateTruncating(min), hi = double.CreateTruncating(max);
        double width = hi - lo;
        bool finite = double.IsFinite(width);
        Rng r = rng;
        for (int i = 0; i < genes.Length; i++)
        {
            if (r.NextDouble() < rate)
            {
                double t = r.NextDouble();
                genes[i] = ToDomain(finite ? lo + width * t : lo * (1.0 - t) + hi * t, min, max);
            }
        }
        rng = r;
    }

    public static void RandomReset<T>(Span<T> genes, T min, T max, GeometricSkip skip, ref Rng rng)
        where T : unmanaged, IBinaryFloatingPointIeee754<T>
    {
        if (genes.Length < GeometricSkip.BernoulliThreshold)
        {
            RandomReset(genes, min, max, skip.Rate, ref rng);
            return;
        }
        double lo = double.CreateTruncating(min), hi = double.CreateTruncating(max);
        double width = hi - lo;
        bool finite = double.IsFinite(width);
        Rng r = rng;
        for (int i = skip.Next(ref r); i < genes.Length; i += 1 + skip.Next(ref r))
        {
            double t = r.NextDouble();
            genes[i] = ToDomain(finite ? lo + width * t : lo * (1.0 - t) + hi * t, min, max);
        }
        rng = r;
    }

    /// <summary>child = t*a + (1-t)*b with one random t; the result stays between the parents.</summary>
    public static void Arithmetic<T>(ReadOnlySpan<T> a, ReadOnlySpan<T> b, Span<T> child, ref Rng rng)
        where T : unmanaged, IBinaryFloatingPointIeee754<T>
    {
        T t = T.CreateTruncating(rng.NextDouble());
        T s = T.One - t;
        if (Vector.IsHardwareAccelerated && child.Length >= Vector<T>.Count && (typeof(T) == typeof(float) || typeof(T) == typeof(double)))
        {
            ArithmeticWide(a, b, child, t, s);
            return;
        }
        ArithmeticFrom(0, a, b, child, t, s);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ArithmeticWide<T>(ReadOnlySpan<T> a, ReadOnlySpan<T> b, Span<T> child, T t, T s)
        where T : unmanaged, IBinaryFloatingPointIeee754<T>
    {
        int i = 0;
        {
            if (typeof(T) == typeof(float) && child.Length >= Vector<float>.Count)
            {
                int w = Vector<float>.Count;
                ReadOnlySpan<float> fa = MemoryMarshal.CreateReadOnlySpan(ref Unsafe.As<T, float>(ref MemoryMarshal.GetReference(a)), child.Length);
                ReadOnlySpan<float> fb = MemoryMarshal.CreateReadOnlySpan(ref Unsafe.As<T, float>(ref MemoryMarshal.GetReference(b)), child.Length);
                Span<float> fc = MemoryMarshal.CreateSpan(ref Unsafe.As<T, float>(ref MemoryMarshal.GetReference(child)), child.Length);
                var vt = new Vector<float>(float.CreateTruncating(t));
                var vs = new Vector<float>(float.CreateTruncating(s));
                for (; i <= fc.Length - w; i += w)
                {
                    var vx = new Vector<float>(fa.Slice(i, w));
                    var vy = new Vector<float>(fb.Slice(i, w));
                    var vlo = Vector.Min(vx, vy);
                    var vhi = Vector.Max(vx, vy);
                    Vector.Max(vlo, Vector.Min(vhi, vt * vx + vs * vy)).CopyTo(fc.Slice(i, w));
                }
            }
            else if (typeof(T) == typeof(double) && child.Length >= Vector<double>.Count)
            {
                int w = Vector<double>.Count;
                ReadOnlySpan<double> da = MemoryMarshal.CreateReadOnlySpan(ref Unsafe.As<T, double>(ref MemoryMarshal.GetReference(a)), child.Length);
                ReadOnlySpan<double> db = MemoryMarshal.CreateReadOnlySpan(ref Unsafe.As<T, double>(ref MemoryMarshal.GetReference(b)), child.Length);
                Span<double> dc = MemoryMarshal.CreateSpan(ref Unsafe.As<T, double>(ref MemoryMarshal.GetReference(child)), child.Length);
                var vt = new Vector<double>(double.CreateTruncating(t));
                var vs = new Vector<double>(double.CreateTruncating(s));
                for (; i <= dc.Length - w; i += w)
                {
                    var vx = new Vector<double>(da.Slice(i, w));
                    var vy = new Vector<double>(db.Slice(i, w));
                    var vlo = Vector.Min(vx, vy);
                    var vhi = Vector.Max(vx, vy);
                    Vector.Max(vlo, Vector.Min(vhi, vt * vx + vs * vy)).CopyTo(dc.Slice(i, w));
                }
            }
        }
        ArithmeticFrom(i, a, b, child, t, s);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ArithmeticFrom<T>(int i, ReadOnlySpan<T> a, ReadOnlySpan<T> b, Span<T> child, T t, T s)
        where T : unmanaged, IBinaryFloatingPointIeee754<T>
    {
        for (; i < child.Length; i++)
        {
            T x = a[i], y = b[i];
            child[i] = Clamp(t * x + s * y, T.MinNative(x, y), T.MaxNative(y, x));
        }
    }

    /// <summary>BLX-alpha.</summary>
    public static void Blend<T>(ReadOnlySpan<T> a, ReadOnlySpan<T> b, Span<T> child, T min, T max, T alpha, ref Rng rng)
        where T : unmanaged, IBinaryFloatingPointIeee754<T>
    {
        // The vector paths live in their own method, so this one stays small for short genes.
        if (Vector256.IsHardwareAccelerated && child.Length >= 8 && (typeof(T) == typeof(float) || typeof(T) == typeof(double)))
        {
            BlendWide(a, b, child, min, max, alpha, ref rng);
            return;
        }
        Rng r = rng; // a local copy stays in registers; through the ref every draw is a chain of stores and reloads
        BlendFrom(0, a, b, child, min, max, double.CreateTruncating(alpha), ref r);
        rng = r;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void BlendWide<T>(ReadOnlySpan<T> a, ReadOnlySpan<T> b, Span<T> child, T min, T max, T alpha, ref Rng rng)
        where T : unmanaged, IBinaryFloatingPointIeee754<T>
    {
        double al = double.CreateTruncating(alpha);
        double spanFactor = 1.0 + 2.0 * al;
        double dMin = double.CreateTruncating(min), dMax = double.CreateTruncating(max);
        Rng r = rng;
        int i = 0;
        if (double.IsFinite((dMax - dMin) * spanFactor))
        {
            if (typeof(T) == typeof(float) && float.IsFinite((float)((dMax - dMin) * spanFactor)))
            {
                ReadOnlySpan<float> fa = MemoryMarshal.CreateReadOnlySpan(ref Unsafe.As<T, float>(ref MemoryMarshal.GetReference(a)), child.Length);
                ReadOnlySpan<float> fb = MemoryMarshal.CreateReadOnlySpan(ref Unsafe.As<T, float>(ref MemoryMarshal.GetReference(b)), child.Length);
                Span<float> fc = MemoryMarshal.CreateSpan(ref Unsafe.As<T, float>(ref MemoryMarshal.GetReference(child)), child.Length);
                var vMin = Vector256.Create((float)dMin);
                var vMax = Vector256.Create((float)dMax);
                var vAl = Vector256.Create((float)al);
                var vSpan = Vector256.Create((float)spanFactor);
                var vExp = Vector256.Create(0x3F80_0000u);
                var vOne = Vector256<float>.One;
                for (; i <= fc.Length - 8; i += 8)
                {
                    var vx = Vector256.Create<float>(fa.Slice(i, 8));
                    var vy = Vector256.Create<float>(fb.Slice(i, 8));
                    var raw = Vector256.Create(r.NextUInt64(), r.NextUInt64(), r.NextUInt64(), r.NextUInt64()).AsUInt32();
                    var t = (((raw >>> 9) | vExp).AsSingle() - vOne) * vSpan - vAl;
                    var vlo = Vector256.Min(vx, vy);
                    var vhi = Vector256.Max(vx, vy);
                    Vector256.Max(vMin, Vector256.Min(vMax, vlo + (vhi - vlo) * t)).CopyTo(fc.Slice(i, 8));
                }
            }
            else if (typeof(T) == typeof(double))
            {
                ReadOnlySpan<double> da = MemoryMarshal.CreateReadOnlySpan(ref Unsafe.As<T, double>(ref MemoryMarshal.GetReference(a)), child.Length);
                ReadOnlySpan<double> db = MemoryMarshal.CreateReadOnlySpan(ref Unsafe.As<T, double>(ref MemoryMarshal.GetReference(b)), child.Length);
                Span<double> dc = MemoryMarshal.CreateSpan(ref Unsafe.As<T, double>(ref MemoryMarshal.GetReference(child)), child.Length);
                var vMin = Vector256.Create(dMin);
                var vMax = Vector256.Create(dMax);
                var vAl = Vector256.Create(al);
                var vSpan = Vector256.Create(spanFactor);
                var vExp = Vector256.Create(0x3FF0_0000_0000_0000UL);
                var vOne = Vector256<double>.One;
                for (; i <= dc.Length - 4; i += 4)
                {
                    var vx = Vector256.Create<double>(da.Slice(i, 4));
                    var vy = Vector256.Create<double>(db.Slice(i, 4));
                    var raw = Vector256.Create(r.NextUInt64(), r.NextUInt64(), r.NextUInt64(), r.NextUInt64());
                    var t = (((raw >>> 12) | vExp).AsDouble() - vOne) * vSpan - vAl;
                    var vlo = Vector256.Min(vx, vy);
                    var vhi = Vector256.Max(vx, vy);
                    Vector256.Max(vMin, Vector256.Min(vMax, vlo + (vhi - vlo) * t)).CopyTo(dc.Slice(i, 4));
                }
            }
        }

        BlendFrom(i, a, b, child, min, max, al, ref r);
        rng = r;
    }

    /// <summary>Scalar BLX-alpha of items [<paramref name="i"/>, child.Length).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void BlendFrom<T>(int i, ReadOnlySpan<T> a, ReadOnlySpan<T> b, Span<T> child, T min, T max, double al, ref Rng r)
        where T : unmanaged, IBinaryFloatingPointIeee754<T>
    {
        double spanFactor = 1.0 + 2.0 * al;
        for (; i < child.Length; i++)
        {
            double x = double.CreateTruncating(a[i]), y = double.CreateTruncating(b[i]);
            // Native min/max are one instruction each. The operand order makes a NaN in either parent reach lo or hi,
            // so it propagates like Math.Min/Max would; only the sign of a zero can differ.
            double lo = double.MinNative(x, y), hi = double.MaxNative(y, x);
            // Uniform on [lo - alpha*w, hi + alpha*w], expressed as a position relative to [lo, hi].
            double t = r.NextDouble() * spanFactor - al;
            child[i] = ToDomain(Lerp(lo, hi, t), min, max);
        }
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

    /// <summary>Branchless native clamp that does not throw when min &gt; max (min wins) and propagates NaN in <paramref name="x"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static T Clamp<T>(T x, T min, T max)
        where T : unmanaged, IBinaryFloatingPointIeee754<T>
        => T.MaxNative(min, T.MinNative(max, x));
}
