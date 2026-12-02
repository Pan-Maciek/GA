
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
