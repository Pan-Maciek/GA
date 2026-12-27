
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
            if (Vector256.IsHardwareAccelerated)
            {
                if (typeof(T) == typeof(float) && genes.Length >= 8 && float.IsFinite((float)width))
                {
                    ref float rDst = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<T, float>(genes));
                    float fMin = (float)lo, fMax = (float)hi, fWidth = (float)width;
                    var vMin = Vector256.Create(fMin);
                    var vMax = Vector256.Create(fMax);
                    var vWidth = Vector256.Create(fWidth);
                    for (; i <= genes.Length - 8; i += 8)
                    {
                        var u = r.NextUnitVector256Single();
                        Vector256.MaxNative(vMin, Vector256.MinNative(vMax, vMin + vWidth * u)).StoreUnsafe(ref rDst, (nuint)i);
                    }
                }
                else if (typeof(T) == typeof(double) && genes.Length >= 8)
                {
                    ref double rDst = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<T, double>(genes));
                    var vMin = Vector256.Create(lo);
                    var vMax = Vector256.Create(hi);
                    var vWidth = Vector256.Create(width);
                    for (; i <= genes.Length - 4; i += 4)
                    {
                        var u = r.NextUnitVector256Double();
                        Vector256.MaxNative(vMin, Vector256.MinNative(vMax, vMin + vWidth * u)).StoreUnsafe(ref rDst, (nuint)i);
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
        Rng r = rng;
        ulong chance = Rng.ChanceThreshold(rate);
        for (int i = 0; i < genes.Length; i++)
            if (r.Chance(chance)) GaussianOne(ref genes[i], min, max, halfScale, ref r);
        rng = r;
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

    /// <summary>Uniform random single real value in [min, max]. For generated code.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static T RandomUniformSingle<T>(T min, T max, ref Rng rng)
        where T : unmanaged, IBinaryFloatingPointIeee754<T>
    {
        double lo = double.CreateTruncating(min), hi = double.CreateTruncating(max);
        double width = hi - lo, t = rng.NextDouble();
        return ToDomain(double.IsFinite(width) ? lo + width * t : lo * (1.0 - t) + hi * t, min, max);
    }

    /// <summary>Single-scalar BLX-alpha crossover. For generated code.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static T BlendSingle<T>(T a, T b, T min, T max, T alpha, ref Rng rng)
        where T : unmanaged, IBinaryFloatingPointIeee754<T>
    {
        double al = double.CreateTruncating(alpha);
        double x = double.CreateTruncating(a), y = double.CreateTruncating(b);
        double lo = double.MinNative(x, y), hi = double.MaxNative(y, x);
        double t = rng.NextDouble() * (1.0 + 2.0 * al) - al;
        return ToDomain(Lerp(lo, hi, t), min, max);
    }

    /// <summary>Single-scalar arithmetic crossover. For generated code.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static T ArithmeticSingle<T>(T a, T b, ref Rng rng)
        where T : unmanaged, IBinaryFloatingPointIeee754<T>
    {
        T t = T.CreateTruncating(rng.NextDouble());
        return Clamp(t * a + (T.One - t) * b, T.MinNative(a, b), T.MaxNative(b, a));
    }

    /// <summary>Single-scalar SBX crossover. For generated code.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static T SbxSingle<T>(T a, T b, T min, T max, T eta, ref Rng rng)
        where T : unmanaged, IBinaryFloatingPointIeee754<T>
    {
        if (a == b) return Clamp(a, min, max);
        double exponent = 1.0 / (double.CreateTruncating(eta) + 1.0);
        ulong raw = rng.NextUInt64();
        double u = (long)(raw >> 11) * (1.0 / (1UL << 53));
        double beta = u <= 0.5
            ? Math.Pow(2.0 * u, exponent)
            : Math.Pow(1.0 / (2.0 * (1.0 - u)), exponent);
        if ((raw & 1) != 0) beta = -beta;
        double x = double.CreateTruncating(a), y = double.CreateTruncating(b);
        double mid = x * 0.5 + y * 0.5, halfDiff = x * 0.5 - y * 0.5;
        return ToDomain(halfDiff == 0 ? mid : mid + beta * halfDiff, min, max);
    }

    /// <summary>Mutates one gene for sure: what the span overloads do to each element they pick. For generated code.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void GaussianSingle<T>(ref T gene, T min, T max, T sigma, ref Rng rng)
        where T : unmanaged, IBinaryFloatingPointIeee754<T>
    {
        double lo = double.CreateTruncating(min), hi = double.CreateTruncating(max);
        GaussianOne(ref gene, min, max, double.CreateTruncating(sigma) * (hi * 0.5 - lo * 0.5), ref rng);
    }

    /// <inheritdoc cref="GaussianSingle"/>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void PolynomialSingle<T>(ref T gene, T min, T max, T eta, ref Rng rng)
        where T : unmanaged, IBinaryFloatingPointIeee754<T>
    {
        double lo = double.CreateTruncating(min), hi = double.CreateTruncating(max);
        double half = hi * 0.5 - lo * 0.5;
        double power = double.CreateTruncating(eta) + 1.0;
        PolynomialOne(ref gene, min, max, lo, hi, half, power, 1.0 / power, ref rng);
    }

    /// <inheritdoc cref="GaussianSingle"/>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void RandomResetSingle<T>(ref T gene, T min, T max, ref Rng rng)
        where T : unmanaged, IBinaryFloatingPointIeee754<T>
    {
        double lo = double.CreateTruncating(min), hi = double.CreateTruncating(max);
        double width = hi - lo, t = rng.NextDouble();
        gene = ToDomain(double.IsFinite(width) ? lo + width * t : lo * (1.0 - t) + hi * t, min, max);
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
        double lo = double.CreateTruncating(min), hi = double.CreateTruncating(max);
        double half = hi * 0.5 - lo * 0.5;
        double power = double.CreateTruncating(eta) + 1.0, invPower = 1.0 / power;
        Rng r = rng;
        ulong chance = Rng.ChanceThreshold(rate);
        for (int i = 0; i < genes.Length; i++)
            if (r.Chance(chance)) PolynomialOne(ref genes[i], min, max, lo, hi, half, power, invPower, ref r);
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
        double lo = double.CreateTruncating(min), hi = double.CreateTruncating(max);
        double half = hi * 0.5 - lo * 0.5;
        double power = double.CreateTruncating(eta) + 1.0, invPower = 1.0 / power;
        Rng r = rng;
        for (int i = skip.Next(ref r); i < genes.Length; i += 1 + skip.Next(ref r))
            PolynomialOne(ref genes[i], min, max, lo, hi, half, power, invPower, ref r);
        rng = r;
    }

    private static void PolynomialOne<T>(ref T gene, T min, T max, double lo, double hi, double half, double power, double invPower, ref Rng rng)
        where T : unmanaged, IBinaryFloatingPointIeee754<T>
    {
        double u = rng.NextDouble();
        if (!(half > 0)) return;
        double x = double.CreateTruncating(Clamp(gene, min, max));
        // The share of the domain on the side the value moves to; the step never exceeds it.
        bool down = u < 0.5;
        double room = (down ? x * 0.5 - lo * 0.5 : hi * 0.5 - x * 0.5) / half;
        double t = down ? 2.0 * u : 2.0 * (1.0 - u); // uniform in (0, 1]; 1 is no step, 0 the whole room
        double step = 1.0 - Math.Pow(t + (1.0 - t) * Math.Pow(1.0 - room, power), invPower);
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
        ulong chance = Rng.ChanceThreshold(rate);
        for (int i = 0; i < genes.Length; i++)
        {
            if (r.Chance(chance))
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
        int i = 0, len = child.Length;
        if (a.Length >= len && b.Length >= len)
        {
            if (typeof(T) == typeof(float) && len >= Vector<float>.Count)
            {
                int w = Vector<float>.Count;
                ref float ra = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<T, float>(a));
                ref float rb = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<T, float>(b));
                ref float rc = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<T, float>(child));
                var vt = new Vector<float>(float.CreateTruncating(t));
                var vs = new Vector<float>(float.CreateTruncating(s));
                for (; i <= len - w; i += w)
                {
                    var vx = Vector.LoadUnsafe(ref ra, (nuint)i);
                    var vy = Vector.LoadUnsafe(ref rb, (nuint)i);
                    var vlo = Vector.MinNative(vx, vy);
                    var vhi = Vector.MaxNative(vy, vx);
                    Vector.MaxNative(vlo, Vector.MinNative(vhi, vt * vx + vs * vy)).StoreUnsafe(ref rc, (nuint)i);
                }
            }
            else if (typeof(T) == typeof(double) && len >= Vector<double>.Count)
            {
                int w = Vector<double>.Count;
                ref double ra = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<T, double>(a));
                ref double rb = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<T, double>(b));
                ref double rc = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<T, double>(child));
                var vt = new Vector<double>(double.CreateTruncating(t));
                var vs = new Vector<double>(double.CreateTruncating(s));
                for (; i <= len - w; i += w)
                {
                    var vx = Vector.LoadUnsafe(ref ra, (nuint)i);
                    var vy = Vector.LoadUnsafe(ref rb, (nuint)i);
                    var vlo = Vector.MinNative(vx, vy);
                    var vhi = Vector.MaxNative(vy, vx);
                    Vector.MaxNative(vlo, Vector.MinNative(vhi, vt * vx + vs * vy)).StoreUnsafe(ref rc, (nuint)i);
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
            int len = child.Length;
            if (typeof(T) == typeof(float) && float.IsFinite((float)((dMax - dMin) * spanFactor)) && a.Length >= len && b.Length >= len)
            {
                ref float ra = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<T, float>(a));
                ref float rb = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<T, float>(b));
                ref float rc = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<T, float>(child));
                var vMin = Vector256.Create((float)dMin);
                var vMax = Vector256.Create((float)dMax);
                var vAl = Vector256.Create((float)al);
                var vSpan = Vector256.Create((float)spanFactor);
                for (; i <= len - 8; i += 8)
                {
                    var vx = Vector256.LoadUnsafe(ref ra, (nuint)i);
                    var vy = Vector256.LoadUnsafe(ref rb, (nuint)i);
                    var t = r.NextUnitVector256Single() * vSpan - vAl;
                    var vlo = Vector256.MinNative(vx, vy);
                    var vhi = Vector256.MaxNative(vy, vx);
                    Vector256.MaxNative(vMin, Vector256.MinNative(vMax, vlo + (vhi - vlo) * t)).StoreUnsafe(ref rc, (nuint)i);
                }
            }
            else if (typeof(T) == typeof(double) && a.Length >= len && b.Length >= len)
            {
                ref double ra = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<T, double>(a));
                ref double rb = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<T, double>(b));
                ref double rc = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<T, double>(child));
                var vMin = Vector256.Create(dMin);
                var vMax = Vector256.Create(dMax);
                var vAl = Vector256.Create(al);
                var vSpan = Vector256.Create(spanFactor);
                for (; i <= len - 4; i += 4)
                {
                    var vx = Vector256.LoadUnsafe(ref ra, (nuint)i);
                    var vy = Vector256.LoadUnsafe(ref rb, (nuint)i);
                    var t = r.NextUnitVector256Double() * vSpan - vAl;
                    var vlo = Vector256.MinNative(vx, vy);
                    var vhi = Vector256.MaxNative(vy, vx);
                    Vector256.MaxNative(vMin, Vector256.MinNative(vMax, vlo + (vhi - vlo) * t)).StoreUnsafe(ref rc, (nuint)i);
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
    /// Differential Evolution trial vector with binomial crossover and JADE/SHADE midpoint boundary repair:
    /// when <paramref name="currentToBase"/> is true, <c>v = target + F * (baseDonor - target) + F * (diffA - diffB)</c>;
    /// otherwise <c>v = baseDonor + F * (diffA - diffB)</c>.
    /// </summary>
    public static void DifferentialTrial<T>(
        ReadOnlySpan<T> target, ReadOnlySpan<T> baseDonor, ReadOnlySpan<T> diffA, ReadOnlySpan<T> diffB,
        Span<T> trial, T min, T max, float scaleFactor, float crossoverRate, bool currentToBase, int forcedIndex, ref Rng rng)
        where T : unmanaged, IBinaryFloatingPointIeee754<T>
    {
        if (Vector256.IsHardwareAccelerated
            && ((typeof(T) == typeof(float) && trial.Length >= 8) || (typeof(T) == typeof(double) && trial.Length >= 4)))
        {
            DifferentialTrialWide(target, baseDonor, diffA, diffB, trial, min, max, scaleFactor, crossoverRate, currentToBase, forcedIndex, ref rng);
            return;
        }
        Rng r = rng;
        DifferentialTrialFrom(0, target, baseDonor, diffA, diffB, trial, min, max, scaleFactor, crossoverRate, currentToBase, forcedIndex, ref r);
        rng = r;
    }

    /// <summary>Single-scalar Differential Evolution trial with midpoint boundary repair. For generated code.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static T DifferentialTrialSingle<T>(
        T target, T baseDonor, T diffA, T diffB, T min, T max,
        float scaleFactor, float crossoverRate, bool currentToBase, bool force, ref Rng rng)
        where T : unmanaged, IBinaryFloatingPointIeee754<T>
        => DifferentialTrialSingle(target, baseDonor, diffA, diffB, min, max, scaleFactor, Rng.ChanceThreshold(crossoverRate), currentToBase, force, ref rng);

    /// <summary>Single-scalar Differential Evolution trial with precomputed crossover threshold. For generated code.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static T DifferentialTrialSingle<T>(
        T target, T baseDonor, T diffA, T diffB, T min, T max,
        float scaleFactor, ulong crThreshold, bool currentToBase, bool force, ref Rng rng)
        where T : unmanaged, IBinaryFloatingPointIeee754<T>
    {
        if (!force && !rng.Chance(crThreshold))
            return target;
        return DifferentialMutant(target, baseDonor, diffA, diffB, min, max, scaleFactor, currentToBase);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void DifferentialTrialWide<T>(
        ReadOnlySpan<T> target, ReadOnlySpan<T> baseDonor, ReadOnlySpan<T> diffA, ReadOnlySpan<T> diffB,
        Span<T> trial, T min, T max, float scaleFactor, float crossoverRate, bool currentToBase, int forcedIndex, ref Rng rng)
        where T : unmanaged, IBinaryFloatingPointIeee754<T>
    {
        double dMin = double.CreateTruncating(min), dMax = double.CreateTruncating(max);
        int len = trial.Length;
        Rng r = rng;
        int i = 0;
        // Precompute forced element before SIMD writes to trial, keeping the method alias-safe when trial aliases an input.
        bool hasForced = (uint)forcedIndex < (uint)len && crossoverRate < 1f
            && target.Length >= len && baseDonor.Length >= len && diffA.Length >= len && diffB.Length >= len;
        T forcedValue = hasForced
            ? DifferentialMutant(target[forcedIndex], baseDonor[forcedIndex], diffA[forcedIndex], diffB[forcedIndex], min, max, scaleFactor, currentToBase)
            : default;

        if (double.IsFinite((dMax - dMin) * 4.0)
            && target.Length >= len && baseDonor.Length >= len && diffA.Length >= len && diffB.Length >= len)
        {
            if (typeof(T) == typeof(float) && float.IsFinite((float)((dMax - dMin) * 4.0)))
            {
                ref float rx = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<T, float>(target));
                ref float rb = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<T, float>(baseDonor));
                ref float ra = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<T, float>(diffA));
                ref float rc = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<T, float>(diffB));
                ref float rt = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<T, float>(trial));
                var vMin = Vector256.Create((float)dMin);
                var vMax = Vector256.Create((float)dMax);
                var vHalf = Vector256.Create(0.5f);
                var vMinHalf = vMin * vHalf;
                var vMaxHalf = vMax * vHalf;
                var vF = Vector256.Create(scaleFactor);
                var vCr = Vector256.Create(crossoverRate);
                bool all = crossoverRate >= 1f;
                for (; i <= len - 8; i += 8)
                {
                    var vx = Vector256.LoadUnsafe(ref rx, (nuint)i);
                    var vb = Vector256.LoadUnsafe(ref rb, (nuint)i);
                    var va = Vector256.LoadUnsafe(ref ra, (nuint)i);
                    var vc = Vector256.LoadUnsafe(ref rc, (nuint)i);
                    var vv = currentToBase
                        ? vx + vF * (vb - vx) + vF * (va - vc)
                        : vb + vF * (va - vc);
                    var vxClampedHalf = Vector256.MaxNative(vMin, Vector256.MinNative(vMax, vx)) * vHalf;
                    vv = Vector256.ConditionalSelect(Vector256.LessThan(vv, vMin), vMinHalf + vxClampedHalf, vv);
                    vv = Vector256.ConditionalSelect(Vector256.GreaterThan(vv, vMax), vMaxHalf + vxClampedHalf, vv);
                    vv = Vector256.MaxNative(vMin, Vector256.MinNative(vMax, vv));
                    var res = all ? vv : Vector256.ConditionalSelect(Vector256.LessThan(r.NextUnitVector256Single(), vCr), vv, vx);
                    res.StoreUnsafe(ref rt, (nuint)i);
                }
            }
            else if (typeof(T) == typeof(double))
            {
                ref double rx = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<T, double>(target));
                ref double rb = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<T, double>(baseDonor));
                ref double ra = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<T, double>(diffA));
                ref double rc = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<T, double>(diffB));
                ref double rt = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<T, double>(trial));
                var vMin = Vector256.Create(dMin);
                var vMax = Vector256.Create(dMax);
                var vHalf = Vector256.Create(0.5);
                var vMinHalf = vMin * vHalf;
                var vMaxHalf = vMax * vHalf;
                var vF = Vector256.Create((double)scaleFactor);
                var vCr = Vector256.Create((double)crossoverRate);
                bool all = crossoverRate >= 1f;
                for (; i <= len - 4; i += 4)
                {
                    var vx = Vector256.LoadUnsafe(ref rx, (nuint)i);
                    var vb = Vector256.LoadUnsafe(ref rb, (nuint)i);
                    var va = Vector256.LoadUnsafe(ref ra, (nuint)i);
                    var vc = Vector256.LoadUnsafe(ref rc, (nuint)i);
                    var vv = currentToBase
                        ? vx + vF * (vb - vx) + vF * (va - vc)
                        : vb + vF * (va - vc);
                    var vxClampedHalf = Vector256.MaxNative(vMin, Vector256.MinNative(vMax, vx)) * vHalf;
                    vv = Vector256.ConditionalSelect(Vector256.LessThan(vv, vMin), vMinHalf + vxClampedHalf, vv);
                    vv = Vector256.ConditionalSelect(Vector256.GreaterThan(vv, vMax), vMaxHalf + vxClampedHalf, vv);
                    vv = Vector256.MaxNative(vMin, Vector256.MinNative(vMax, vv));
                    var res = all ? vv : Vector256.ConditionalSelect(Vector256.LessThan(r.NextUnitVector256Double(), vCr), vv, vx);
                    res.StoreUnsafe(ref rt, (nuint)i);
                }
            }
        }

        if (hasForced && (uint)forcedIndex < (uint)i)
            trial[forcedIndex] = forcedValue;

        DifferentialTrialFrom(i, target, baseDonor, diffA, diffB, trial, min, max, scaleFactor, crossoverRate, currentToBase, forcedIndex, ref r);
        rng = r;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void DifferentialTrialFrom<T>(
        int i, ReadOnlySpan<T> target, ReadOnlySpan<T> baseDonor, ReadOnlySpan<T> diffA, ReadOnlySpan<T> diffB,
        Span<T> trial, T min, T max, float scaleFactor, float crossoverRate, bool currentToBase, int forcedIndex, ref Rng r)
        where T : unmanaged, IBinaryFloatingPointIeee754<T>
    {
        ulong crThreshold = Rng.ChanceThreshold(crossoverRate);
        for (; i < trial.Length; i++)
        {
            if (i == forcedIndex || r.Chance(crThreshold))
                trial[i] = DifferentialMutant(target[i], baseDonor[i], diffA[i], diffB[i], min, max, scaleFactor, currentToBase);
            else
                trial[i] = target[i];
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static T DifferentialMutant<T>(T target, T baseDonor, T diffA, T diffB, T min, T max, double f, bool currentToBase)
        where T : unmanaged, IBinaryFloatingPointIeee754<T>
    {
        double lo = double.CreateTruncating(min), hi = double.CreateTruncating(max);
        double x = double.CreateTruncating(target);
        double b = double.CreateTruncating(baseDonor);
        double a = double.CreateTruncating(diffA);
        double c = double.CreateTruncating(diffB);
        double v = currentToBase
            ? x + f * (b - x) + f * (a - c)
            : b + f * (a - c);
        if (!double.IsFinite(v))
        {
            double halfDiff = a * 0.5 - c * 0.5;
            v = currentToBase
                ? x + (f * (b * 0.5 - x * 0.5) + f * halfDiff) * 2.0
                : b + (f * halfDiff) * 2.0;
        }
        if (v < lo)
        {
            double xc = double.MaxNative(lo, double.MinNative(hi, x));
            v = lo * 0.5 + xc * 0.5;
        }
        else if (v > hi)
        {
            double xc = double.MaxNative(lo, double.MinNative(hi, x));
            v = hi * 0.5 + xc * 0.5;
        }
        return ToDomain(v, min, max);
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
