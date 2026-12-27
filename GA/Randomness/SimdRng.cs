namespace GA;

/// <summary>
/// Four parallel 64-bit xoshiro256 lanes in <see cref="Vector256{T}"/>, seeded from a scalar <see cref="Rng"/>.
/// Breaks the serial latency chain and GPR-to-YMM crossing cost in wide vectorized operator loops while remaining
/// completely deterministic and zero-allocation.
/// </summary>
internal struct Rng4x64
{
    // Distinct per-lane Weyl constants (multiples of 0x9E3779B9u). Because Mix32 is a bijection on uint
    // and C0 != C1 in every lane, _s0 != _s1 in every lane, guaranteeing no lane can ever be all-zero.
    internal static readonly Vector256<uint> C0 = Vector256.Create(
        0x9E3779B9u, 0x3C6EF372u, 0xDAA66D2Bu, 0x78DDE6E4u,
        0x1715609Du, 0xB54CDA56u, 0x5384540Fu, 0xF1BBCDC8u);
    internal static readonly Vector256<uint> C1 = Vector256.Create(
        0x8FF34781u, 0x2E2AC13Au, 0xCC623AF3u, 0x6A99B4ACu,
        0x08D12E65u, 0xA708A81Eu, 0x454021D7u, 0xE3779B90u);
    internal static readonly Vector256<uint> C2 = Vector256.Create(
        0x81AF1549u, 0x1FE68F02u, 0xBE1E08BBu, 0x5C558274u,
        0xFA8CFC2Du, 0x98C475E6u, 0x36FBEF9Fu, 0xD5336958u);
    internal static readonly Vector256<uint> C3 = Vector256.Create(
        0x736AE311u, 0x11A25CCAu, 0xAFD9D683u, 0x4E11503Cu,
        0xEC48C9F5u, 0x8A8043AEu, 0x28B7BD67u, 0xC6EF3720u);

    private Vector256<ulong> _s0, _s1, _s2, _s3;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Rng4x64(ref Rng rng)
    {
        var seed = Vector256.Create(rng.NextUInt64(), rng.NextUInt64(), rng.NextUInt64(), rng.NextUInt64()).AsUInt32();
        _s0 = Mix32(seed + C0).AsUInt64();
        _s1 = Mix32(seed + C1).AsUInt64();
        _s2 = Mix32(seed + C2).AsUInt64();
        _s3 = Mix32(seed + C3).AsUInt64();
    }

    /// <summary>MurmurHash3 32-bit finalizer (bijection on uint) evaluated across 8 lanes in parallel.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Vector256<uint> Mix32(Vector256<uint> x)
    {
        x ^= x >>> 16;
        x *= Vector256.Create(0x85EBCA6Bu);
        x ^= x >>> 13;
        x *= Vector256.Create(0xC2B2AE35u);
        return x ^ (x >>> 16);
    }

    /// <summary>Four 64-bit xoshiro256+ values (use upper bits, e.g. floating-point mantissa and thresholds).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vector256<ulong> NextUInt64Plus()
    {
        var result = _s0 + _s3;
        Step();
        return result;
    }

    /// <summary>Four full-quality 64-bit xoshiro256++ values (all 64 bits pass statistical suites).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vector256<ulong> NextUInt64PlusPlus()
    {
        var sum = _s0 + _s3;
        var result = ((sum << 23) | (sum >>> 41)) + _s0;
        Step();
        return result;
    }

    /// <summary>Four uniform doubles in [0, 1).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vector256<double> NextUnitDoubles()
        => ((NextUInt64Plus() >>> 12) | Vector256.Create(0x3FF0_0000_0000_0000UL)).AsDouble() - Vector256<double>.One;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void Step()
    {
        var t = _s1 << 17;
        _s2 ^= _s0;
        _s3 ^= _s1;
        _s1 ^= _s2;
        _s0 ^= _s3;
        _s2 ^= t;
        _s3 = (_s3 << 45) | (_s3 >>> 19);
    }
}

/// <summary>
/// Eight parallel 32-bit xoshiro128 lanes in <see cref="Vector256{T}"/>, seeded from a scalar <see cref="Rng"/>.
/// Generates 8 floats or 8 32-bit integers per step with zero GPR-to-YMM transfers inside the loop.
/// </summary>
internal struct Rng8x32
{
    private Vector256<uint> _s0, _s1, _s2, _s3;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Rng8x32(ref Rng rng)
    {
        var seed = Vector256.Create(rng.NextUInt64(), rng.NextUInt64(), rng.NextUInt64(), rng.NextUInt64()).AsUInt32();
        _s0 = Rng4x64.Mix32(seed + Rng4x64.C0);
        _s1 = Rng4x64.Mix32(seed + Rng4x64.C1);
        _s2 = Rng4x64.Mix32(seed + Rng4x64.C2);
        _s3 = Rng4x64.Mix32(seed + Rng4x64.C3);
    }

    /// <summary>Eight 32-bit xoshiro128+ values (use upper bits, e.g. floats).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vector256<uint> NextUInt32Plus()
    {
        var result = _s0 + _s3;
        Step();
        return result;
    }

    /// <summary>Eight full-quality 32-bit xoshiro128++ values.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vector256<uint> NextUInt32PlusPlus()
    {
        var sum = _s0 + _s3;
        var result = ((sum << 7) | (sum >>> 25)) + _s0;
        Step();
        return result;
    }

    /// <summary>Eight uniform floats in [0, 1).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vector256<float> NextUnitSingles()
        => ((NextUInt32Plus() >>> 9) | Vector256.Create(0x3F80_0000u)).AsSingle() - Vector256<float>.One;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void Step()
    {
        var t = _s1 << 9;
        _s2 ^= _s0;
        _s3 ^= _s1;
        _s1 ^= _s2;
        _s0 ^= _s3;
        _s2 ^= t;
        _s3 = (_s3 << 11) | (_s3 >>> 21);
    }
}
