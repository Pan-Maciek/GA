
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
        : this(StreamKey(seed, stream), index)
    {
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private Rng(ulong streamKey, ulong index)
    {
        ulong x = streamKey ^ Mix(index * 0x9E3779B97F4A7C15UL + 0x8CB92BA72F3D8DD7UL);
        _s0 = SplitMix(ref x);
        _s1 = SplitMix(ref x);
        _s2 = SplitMix(ref x);
        _s3 = SplitMix(ref x);
    }

    /// <summary>Pre-mixes the loop-invariant seed and stream for <see cref="FromStreamKey"/>.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong StreamKey(ulong seed, ulong stream) => Mix(seed) ^ Mix(stream + 0x632BE59BD9B4E019UL);

    /// <summary>Equivalent to <c>new Rng(seed, stream, index)</c> with a precomputed <see cref="StreamKey"/>.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Rng FromStreamKey(ulong streamKey, ulong index) => new(streamKey, index);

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
        // Odd multiples of 2^-51 in (-1, 1), disjoint from the low 7 bits used for idx; the exact 2^-51 factor is folded into WScale.
        ref readonly ZigguratLayer layer = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(Ziggurat.Layers), idx);
        double val = (((long)raw >> 12) | 1L) * layer.WScale;
        if (Math.Abs(val) < layer.XNext) return val;
        // The non-inlined call takes its receiver's address. Handing it a copy keeps this generator (usually a local of a
        // hot loop) in registers; calling it on this one would pin it to the stack for the whole method.
        Rng copy = this;
        val = copy.NextGaussianSlow(idx, (long)raw < 0, val);
        this = copy;
        return val;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private double NextGaussianSlow(int idx, bool negative, double val)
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
                return negative ? -(Ziggurat.R + tx) : Ziggurat.R + tx;
            }
            if (Ziggurat.Y[idx] + NextDouble() * (Ziggurat.Y[idx + 1] - Ziggurat.Y[idx]) < Math.Exp(-0.5 * val * val))
                return val;

            ulong raw = NextUInt64();
            idx = (int)(raw & 127);
            negative = (long)raw < 0;
            ref readonly ZigguratLayer layer = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(Ziggurat.Layers), idx);
            val = (((long)raw >> 12) | 1L) * layer.WScale;
            if (Math.Abs(val) < layer.XNext) return val;
        }
    }

    /// <summary>Standard exponential sample, Exp(1) (256-layer Marsaglia &amp; Tsang Ziggurat): no logarithm in ~99% of draws.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public double NextExponential()
    {
        ulong raw = NextUInt64();
        int idx = (int)(raw & 255);
        // Multiples of 2^-53 in [0, 1), from the 53 bits above the 8 used for idx and 3 unused; the exact 2^-53 factor is folded into WScale.
        ref readonly ZigguratLayer layer = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(ExponentialZiggurat.Layers), idx);
        double val = (long)(raw >> 11) * layer.WScale;
        if (val < layer.XNext) return val;
        Rng copy = this; // see NextGaussian
        val = copy.NextExponentialSlow(idx, val);
        this = copy;
        return val;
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
            ref readonly ZigguratLayer layer = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(ExponentialZiggurat.Layers), idx);
            val = (long)(raw >> 11) * layer.WScale;
            if (val < layer.XNext) return val;
        }
    }

    private readonly record struct ZigguratLayer(double WScale, double XNext);

    /// <summary>Layers of equal area V under e^-x: layer i ≥ 1 spans x in [0, X[i]) and y in [Y[i], Y[i + 1]).</summary>
    private static class ExponentialZiggurat
    {
        public const double R = 7.69711747013104972;
        private const double V = 3.9496598225815571993e-3;
        public static readonly ZigguratLayer[] Layers = new ZigguratLayer[256];
        public static readonly double[] Y = new double[257];

        static ExponentialZiggurat()
        {
            double[] x = new double[257];
            double dn = R;
            double f = Math.Exp(-dn);
            x[1] = dn;
            Y[1] = f;
            double w0 = V / f; // the base layer with its tail, as a rectangle of the same area
            for (int i = 2; i <= 255; i++)
            {
                f += V / dn;
                dn = -Math.Log(f);
                x[i] = dn;
                Y[i] = f;
            }
            x[256] = 0.0;
            Y[256] = 1.0;
            const double scale = 1.0 / (1UL << 53);
            Layers[0] = new(w0 * scale, x[1]);
            for (int i = 1; i <= 255; i++)
                Layers[i] = new(x[i] * scale, x[i + 1]);
        }
    }

    private static class Ziggurat
    {
        public const double R = 3.442619855899;
        private const double V = 9.91256303526217e-3;
        public static readonly ZigguratLayer[] Layers = new ZigguratLayer[128];
        public static readonly double[] Y = new double[129];

        static Ziggurat()
        {
            double[] x = new double[129];
            double dn = R;
            double f = Math.Exp(-0.5 * dn * dn);
            x[1] = dn;
            Y[1] = f;
            double w0 = V / f;
            for (int i = 2; i <= 127; i++)
            {
                f += V / dn;
                dn = Math.Sqrt(-2.0 * Math.Log(f));
                x[i] = dn;
                Y[i] = f;
            }
            x[128] = 0.0;
            Y[128] = 1.0;
            const double scale = 1.0 / (1UL << 51);
            Layers[0] = new(w0 * scale, x[1]);
            for (int i = 1; i <= 127; i++)
                Layers[i] = new(x[i] * scale, x[i + 1]);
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
