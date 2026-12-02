using System.Runtime.CompilerServices;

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

    /// <summary>Uniform in [0, exclusiveMax).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int NextInt(int exclusiveMax) => (int)Math.BigMul(NextUInt64(), (ulong)exclusiveMax, out _);

    /// <summary>Uniform in [min, max] (both inclusive).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public long NextInt64(long min, long max)
    {
        ulong range = (ulong)(max - min) + 1;
        if (range == 0) return (long)NextUInt64(); // full 64-bit range
        return min + (long)Math.BigMul(NextUInt64(), range, out _);
    }

    /// <summary>Standard normal sample (Box-Muller).</summary>
    public double NextGaussian()
    {
        double u1 = 1.0 - NextDouble(); // (0, 1]
        double u2 = NextDouble();
        return Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2);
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

/// <summary>
/// Draws the gap between successive successes of independent Bernoulli(rate) trials, so
/// low-rate mutation costs O(mutations) instead of O(genes) random numbers.
/// </summary>
public readonly struct GeometricSkip
{
    /// <summary>Returned by <see cref="Next"/> when no further element is selected.</summary>
    public const int Never = 1 << 30;

    /// <summary>
    /// Spans shorter than this are cheaper to mutate with one Bernoulli trial per element than
    /// with the logarithms a <see cref="GeometricSkip"/> needs.
    /// </summary>
    internal const int BernoulliThreshold = 8;

    private readonly double _invLog;
    private readonly float _rate;
    private readonly byte _mode; // 0 = sample, 1 = every element, 2 = never

    public GeometricSkip(float rate)
    {
        _rate = rate;
        if (rate >= 1f) _mode = 1;
        else if (!(rate > 0f)) _mode = 2;
        else
        {
            // log(1 - rate) computed without cancellation: for tiny rates 1 - rate rounds to 1.
            double log = Log1p(-(double)rate);
            if (double.IsFinite(log) && log < 0) _invLog = 1.0 / log;
            else _mode = 2;
        }
    }

    /// <summary>Per-element mutation probability this skip sampler was built for.</summary>
    public float Rate => _rate;

    /// <summary>Number of elements to skip before the next selected one, at most <see cref="Never"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int Next(ref Rng rng)
    {
        if (_mode != 0) return _mode == 1 ? 0 : Never;
        // Uniform on the 2^52 odd multiples of 2^-53 in (0, 1): exact in IEEE-754 double, never 0 or 1.
        double u = (long)((rng.NextUInt64() >> 11) | 1UL) * (1.0 / (1UL << 53));
        double skip = Math.Log(u) * _invLog;
        // Catches NaN, +Inf and anything that would not fit an int.
        if (!(skip < Never) || skip < 0) return Never;
        return (int)skip;
    }

    /// <summary>log(1 + x), accurate for small |x| (x &gt; -1).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static double Log1p(double x)
    {
        double u = 1.0 + x;
        if (u == 1.0) return x;
        // Corrects the rounding error of 1 + x (Goldberg, "What every computer scientist ...").
        return Math.Log(u) * (x / (u - 1.0));
    }
}
