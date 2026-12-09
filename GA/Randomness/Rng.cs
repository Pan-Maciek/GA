
namespace GA;

/// <summary>
/// xoshiro256** generator. A mutable struct: always pass it by <c>ref</c>.
/// The engine derives one generator per (seed, generation, individual), so results are
/// deterministic regardless of how work is split between threads.
/// </summary>
public struct Rng
{
    private ulong _s0, _s1, _s2, _s3;

    public Rng(ulong seed) : this(seed, 0, 0) { }

    public Rng(ulong seed, ulong stream, ulong index)
    {
        ulong x = Mix(seed) ^ Mix(stream + 0x632BE59BD9B4E019UL) ^ Mix(index * 0x9E3779B97F4A7C15UL + 0x8CB92BA72F3D8DD7UL);
        _s0 = SplitMix(ref x);
        _s1 = SplitMix(ref x);
        _s2 = SplitMix(ref x);
        _s3 = SplitMix(ref x);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ulong NextUInt64()
    {
        ulong result = ulong.RotateLeft(_s1 * 5, 7) * 9;
        ulong t = _s1 << 17;
        _s2 ^= _s0;
        _s3 ^= _s1;
        _s1 ^= _s2;
        _s0 ^= _s3;
        _s2 ^= t;
        _s3 = ulong.RotateLeft(_s3, 45);
        return result;
    }

    /// <summary>Uniform in [0, 1).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public float NextFloat() => (long)(NextUInt64() >> 40) * (1.0f / (1 << 24)); // long: see NextDouble

    /// <summary>Uniform in [0, 1).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public double NextDouble() => (long)(NextUInt64() >> 11) * (1.0 / (1UL << 53)); // signed: one instruction; ulong -> double needs a branchy sequence before AVX-512

    /// <summary>
    /// The bound for which <see cref="Chance"/> succeeds exactly when <see cref="NextDouble"/> &lt; <paramref name="probability"/>
    /// would, so a loop tests each trial with one integer comparison. NaN and probabilities ≤ 0 never succeed; 1 and above always do.
    /// </summary>
    /// <remarks>
    /// NextDouble is k·2^-53 for the integer k = NextUInt64() >> 11, so k·2^-53 &lt; p ⇔ k &lt; p·2^53 ⇔ k &lt; ⌈p·2^53⌉, and
    /// p·2^53 is exact in double.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong ChanceThreshold(double probability)
        => probability > 0 ? (ulong)(long)Math.Ceiling(Math.Min(probability, 1.0) * (1UL << 53)) : 0;

    /// <summary>One Bernoulli trial against a <see cref="ChanceThreshold"/>. Draws one number, as NextDouble does.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Chance(ulong threshold) => (NextUInt64() >> 11) < threshold;

    /// <summary>Uniform in [0, exclusiveMax).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int NextInt(int exclusiveMax) => (int)Math.BigMul(NextUInt64(), (ulong)exclusiveMax, out _);

    /// <summary>Eight floats uniform in [0, 1), from four draws.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vector256<float> NextUnitVector256Single()
    {
        var raw = Vector256.Create(NextUInt64(), NextUInt64(), NextUInt64(), NextUInt64()).AsUInt32();
        return ((raw >>> 9) | Vector256.Create(0x3F80_0000u)).AsSingle() - Vector256<float>.One;
    }

    /// <summary>Four doubles uniform in [0, 1), from four draws.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vector256<double> NextUnitVector256Double()
    {
        var raw = Vector256.Create(NextUInt64(), NextUInt64(), NextUInt64(), NextUInt64());
        return ((raw >>> 12) | Vector256.Create(0x3FF0_0000_0000_0000UL)).AsDouble() - Vector256<double>.One;
    }

    /// <summary>Uniform in [min, max] (both inclusive).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public long NextInt64(long min, long max)
    {
        ulong range = (ulong)(max - min) + 1;
        if (range == 0) return (long)NextUInt64(); // full 64-bit range
        return min + (long)Math.BigMul(NextUInt64(), range, out _);
    }

    /// <summary>Standard normal sample (128-layer Marsaglia &amp; Tsang Ziggurat).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public double NextGaussian()
    {
        ulong raw = NextUInt64();
        int idx = (int)(raw & 127);
        // Odd multiples of 2^-51 in (-1, 1), disjoint from the low 7 bits used for idx.
        double u = (((long)raw >> 12) | 1L) * (1.0 / (1UL << 51));
        double val = u * Ziggurat.W[idx];
        return Math.Abs(val) < Ziggurat.X[idx + 1] ? val : NextGaussianSlow(idx, u, val);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private double NextGaussianSlow(int idx, double u, double val)
    {
        while (true)
        {
            if (idx == 0)
            {
                double tx, ty;
                do
                {
                    tx = -Math.Log(1.0 - NextDouble()) * (1.0 / Ziggurat.R);
                    ty = -Math.Log(1.0 - NextDouble());
                } while (ty + ty < tx * tx);
                return u >= 0 ? Ziggurat.R + tx : -(Ziggurat.R + tx);
            }
            if (Ziggurat.Y[idx] + NextDouble() * (Ziggurat.Y[idx + 1] - Ziggurat.Y[idx]) < Math.Exp(-0.5 * val * val))
                return val;

            ulong raw = NextUInt64();
            idx = (int)(raw & 127);
            u = (((long)raw >> 12) | 1L) * (1.0 / (1UL << 51));
            val = u * Ziggurat.W[idx];
            if (Math.Abs(val) < Ziggurat.X[idx + 1]) return val;
        }
    }

    /// <summary>Standard exponential sample, Exp(1) (256-layer Marsaglia &amp; Tsang Ziggurat): no logarithm in ~99% of draws.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public double NextExponential()
    {
        ulong raw = NextUInt64();
        int idx = (int)(raw & 255);
        // Multiples of 2^-53 in [0, 1), from the 53 bits above the 8 used for idx and 3 unused.
        double val = (long)(raw >> 11) * (1.0 / (1UL << 53)) * ExponentialZiggurat.W[idx];
        return val < ExponentialZiggurat.X[idx + 1] ? val : NextExponentialSlow(idx, val);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private double NextExponentialSlow(int idx, double val)
    {
        while (true)
        {
            // The base layer's overhang is the tail beyond R, which is R + Exp(1) again.
            if (idx == 0) return ExponentialZiggurat.R - Math.Log(1.0 - NextDouble());
            if (ExponentialZiggurat.Y[idx] + NextDouble() * (ExponentialZiggurat.Y[idx + 1] - ExponentialZiggurat.Y[idx]) < Math.Exp(-val))
                return val;

            ulong raw = NextUInt64();
            idx = (int)(raw & 255);
            val = (long)(raw >> 11) * (1.0 / (1UL << 53)) * ExponentialZiggurat.W[idx];
            if (val < ExponentialZiggurat.X[idx + 1]) return val;
        }
    }

    /// <summary>Layers of equal area V under e^-x: layer i ≥ 1 spans x in [0, X[i]) and y in [Y[i], Y[i + 1]).</summary>
    private static class ExponentialZiggurat
    {
        public const double R = 7.69711747013104972;
        private const double V = 3.9496598225815571993e-3;
        public static readonly double[] W = new double[256];
        public static readonly double[] X = new double[257];
        public static readonly double[] Y = new double[257];

        static ExponentialZiggurat()
        {
            double dn = R;
            double f = Math.Exp(-dn);
            X[1] = dn;
            Y[1] = f;
            W[0] = V / f; // the base layer with its tail, as a rectangle of the same area
            for (int i = 2; i <= 255; i++)
            {
                f += V / dn;
                dn = -Math.Log(f);
                X[i] = dn;
                Y[i] = f;
                W[i - 1] = X[i - 1];
            }
            W[255] = X[255];
            X[256] = 0.0;
            Y[256] = 1.0;
        }
    }

    private static class Ziggurat
    {
        public const double R = 3.442619855899;
        private const double V = 9.91256303526217e-3;
        public static readonly double[] W = new double[128];
        public static readonly double[] X = new double[129];
        public static readonly double[] Y = new double[129];

        static Ziggurat()
        {
            double dn = R;
            double f = Math.Exp(-0.5 * dn * dn);
            X[1] = dn;
            Y[1] = f;
            W[0] = V / f;
            for (int i = 2; i <= 127; i++)
            {
                f += V / dn;
                dn = Math.Sqrt(-2.0 * Math.Log(f));
                X[i] = dn;
                Y[i] = f;
                W[i - 1] = X[i - 1];
            }
            W[127] = X[127];
            X[128] = 0.0;
            Y[128] = 1.0;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong SplitMix(ref ulong x)
    {
        x += 0x9E3779B97F4A7C15UL;
        return Mix(x);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong Mix(ulong z)
    {
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }
}
