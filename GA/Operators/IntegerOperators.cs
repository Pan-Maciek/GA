using System.Runtime.Intrinsics.X86;

namespace GA;

/// <summary>Built-in operators for integer genes.</summary>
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
        Rng r = rng;
        if (Unsafe.SizeOf<T>() <= 8)
        {
            ulong lo64 = ToKey64(min), width64 = Width64(lo64, ToKey64(max));
            // The 8-lane path for int and uint multiplies 32 random bits by the range without rejection, so it is only
            // used where the bias stays below 2^-8 (or the domain is the whole type, which needs no multiply).
            if (Avx2.IsSupported && genes.Length * Unsafe.SizeOf<T>() >= 32
                && (((typeof(T) == typeof(int) || typeof(T) == typeof(uint)) && (width64 < 1UL << 24 || width64 == uint.MaxValue))
                    || typeof(T) == typeof(short) || typeof(T) == typeof(ushort)
                    || typeof(T) == typeof(byte) || typeof(T) == typeof(sbyte)
                    || ((typeof(T) == typeof(long) || typeof(T) == typeof(ulong)) && width64 == ulong.MaxValue)))
            {
                RandomUniformWide(genes, min, lo64, width64, ref r);
                rng = r;
                return;
            }
            for (int i = 0; i < genes.Length; i++)
                genes[i] = FromKey64<T>(lo64 + NextUInt64Range(ref r, width64));
            rng = r;
            return;
        }
        UInt128 lo = ToKey(min), width = Width(lo, ToKey(max));
        for (int i = 0; i < genes.Length; i++)
            genes[i] = FromKey<T>(lo + NextUInt128(ref r, width));
        rng = r;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void RandomUniformWide<T>(Span<T> genes, T min, ulong lo64, ulong width64, ref Rng r)
        where T : unmanaged, IBinaryInteger<T>
    {
        int i = 0, len = genes.Length;
        ulong fullMask = Unsafe.SizeOf<T>() == 8 ? ulong.MaxValue : (1UL << (Unsafe.SizeOf<T>() * 8)) - 1;
        if (width64 == fullMask)
        {
            Span<byte> bytes = MemoryMarshal.AsBytes(genes);
            ref byte rBytes = ref MemoryMarshal.GetReference(bytes);
            int byteLen = bytes.Length;
            int b = 0;
            var simd = new Rng4x64(ref r);
            for (; b <= byteLen - 32; b += 32)
                simd.NextUInt64PlusPlus().AsByte().StoreUnsafe(ref rBytes, (nuint)b);
            i = b / Unsafe.SizeOf<T>();
        }
        else if (typeof(T) == typeof(int) || typeof(T) == typeof(uint))
        {
            ref uint rDst = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<T, uint>(genes));
            uint minBits = typeof(T) == typeof(int) ? (uint)Unsafe.As<T, int>(ref min) : Unsafe.As<T, uint>(ref min);
            var vRange = Vector256.Create(width64 + 1).AsUInt32(); // range in even 32-bit lanes
            var vMin = Vector256.Create(minBits);
            var simd = new Rng8x32(ref r);
            for (; i <= len - 8; i += 8)
            {
                var raw = simd.NextUInt32PlusPlus();
                var even = (Avx2.Multiply(raw, vRange) >>> 32).AsUInt32();
                var odd = Avx2.Multiply((raw.AsUInt64() >>> 32).AsUInt32(), vRange).AsUInt32();
                var off = Avx2.Blend(even, odd, 0b1010_1010);
                (vMin + off).StoreUnsafe(ref rDst, (nuint)i);
            }
        }
        else if (typeof(T) == typeof(short) || typeof(T) == typeof(ushort))
        {
            ref ushort rDst = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<T, ushort>(genes));
            ushort minBits = typeof(T) == typeof(short) ? (ushort)Unsafe.As<T, short>(ref min) : Unsafe.As<T, ushort>(ref min);
            var vMin = Vector256.Create(minBits);
            var vRange = Vector256.Create(width64 + 1).AsUInt32();
            var simd = new Rng8x32(ref r);
            for (; i <= len - 16; i += 16)
            {
                var raw0 = simd.NextUInt32PlusPlus();
                var even0 = (Avx2.Multiply(raw0, vRange) >>> 32).AsUInt32();
                var odd0 = Avx2.Multiply((raw0.AsUInt64() >>> 32).AsUInt32(), vRange).AsUInt32();
                var off0 = Avx2.Blend(even0, odd0, 0b1010_1010).AsInt32();

                var raw1 = simd.NextUInt32PlusPlus();
                var even1 = (Avx2.Multiply(raw1, vRange) >>> 32).AsUInt32();
                var odd1 = Avx2.Multiply((raw1.AsUInt64() >>> 32).AsUInt32(), vRange).AsUInt32();
                var off1 = Avx2.Blend(even1, odd1, 0b1010_1010).AsInt32();

                // Offsets are in [0, 65534], so PackUnsignedSaturate narrows without saturation; lane interleaving is IID-invariant.
                var packed = Avx2.PackUnsignedSaturate(off0, off1);
                (vMin + packed).StoreUnsafe(ref rDst, (nuint)i);
            }
        }
        else if (typeof(T) == typeof(byte) || typeof(T) == typeof(sbyte))
        {
            ref byte rDst = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<T, byte>(genes));
            byte minBits = typeof(T) == typeof(sbyte) ? (byte)Unsafe.As<T, sbyte>(ref min) : Unsafe.As<T, byte>(ref min);
            var vRange = Vector256.Create((ushort)(width64 + 1));
            var vMin = Vector256.Create(minBits);
            var simd = new Rng8x32(ref r);
            for (; i <= len - 32; i += 32)
            {
                var off0 = Avx2.MultiplyHigh(simd.NextUInt32PlusPlus().AsUInt16(), vRange).AsInt16();
                var off1 = Avx2.MultiplyHigh(simd.NextUInt32PlusPlus().AsUInt16(), vRange).AsInt16();
                // Offsets are in [0, 254], so PackUnsignedSaturate extracts the exact low byte.
                var packed = Avx2.PackUnsignedSaturate(off0, off1);
                (vMin + packed).StoreUnsafe(ref rDst, (nuint)i);
            }
        }
        for (; i < len; i++)
            genes[i] = FromKey64<T>(lo64 + NextUInt64Range(ref r, width64));
    }

    public static void RandomReset<T>(Span<T> genes, T min, T max, float rate, ref Rng rng)
        where T : unmanaged, IBinaryInteger<T>
    {
        if (genes.Length >= GeometricSkip.BernoulliThreshold)
        {
            RandomReset(genes, min, max, new GeometricSkip(rate), ref rng);
            return;
        }
        Rng r = rng;
        ulong chance = Rng.ChanceThreshold(rate);
        if (Unsafe.SizeOf<T>() <= 8)
        {
            ulong lo64 = ToKey64(min), width64 = Width64(lo64, ToKey64(max));
            for (int i = 0; i < genes.Length; i++)
                if (r.Chance(chance)) genes[i] = FromKey64<T>(lo64 + NextUInt64Range(ref r, width64));
            rng = r;
            return;
        }
        UInt128 lo = ToKey(min), width = Width(lo, ToKey(max));
        for (int i = 0; i < genes.Length; i++)
            if (r.Chance(chance)) genes[i] = FromKey<T>(lo + NextUInt128(ref r, width));
        rng = r;
    }

    public static void RandomReset<T>(Span<T> genes, T min, T max, GeometricSkip skip, ref Rng rng)
        where T : unmanaged, IBinaryInteger<T>
    {
        if (genes.Length < GeometricSkip.BernoulliThreshold)
        {
            RandomReset(genes, min, max, skip.Rate, ref rng);
            return;
        }
        Rng r = rng;
        if (Unsafe.SizeOf<T>() <= 8)
        {
            ulong lo64 = ToKey64(min), width64 = Width64(lo64, ToKey64(max));
            for (int i = skip.Next(ref r); i < genes.Length; i += 1 + skip.Next(ref r))
                genes[i] = FromKey64<T>(lo64 + NextUInt64Range(ref r, width64));
            rng = r;
            return;
        }
        UInt128 lo = ToKey(min), width = Width(lo, ToKey(max));
        for (int i = skip.Next(ref r); i < genes.Length; i += 1 + skip.Next(ref r))
            genes[i] = FromKey<T>(lo + NextUInt128(ref r, width));
        rng = r;
    }

    /// <summary>Adds a random non-zero step in [-step, step] (step below 1 is treated as 1), clamped to [min, max].</summary>
    public static void Creep<T>(Span<T> genes, T min, T max, int step, float rate, ref Rng rng)
        where T : unmanaged, IBinaryInteger<T>
    {
        if (genes.Length >= GeometricSkip.BernoulliThreshold)
        {
            Creep(genes, min, max, step, new GeometricSkip(rate), ref rng);
            return;
        }
        step = Math.Max(step, 1);
        Rng r = rng;
        ulong chance = Rng.ChanceThreshold(rate);
        if (Unsafe.SizeOf<T>() <= 8)
        {
            ulong lo64 = ToKey64(min), hi64 = ToKey64(max);
            Width64(lo64, hi64);
            for (int i = 0; i < genes.Length; i++)
                if (r.Chance(chance)) CreepOne64(ref genes[i], lo64, hi64, step, ref r);
            rng = r;
            return;
        }
        UInt128 lo = ToKey(min), hi = ToKey(max);
        Width(lo, hi);
        for (int i = 0; i < genes.Length; i++)
            if (r.Chance(chance)) CreepOne(ref genes[i], lo, hi, step, ref r);
        rng = r;
    }

    /// <summary>Adds a random non-zero step in [-step, step] (step below 1 is treated as 1), clamped to [min, max].</summary>
    public static void Creep<T>(Span<T> genes, T min, T max, int step, GeometricSkip skip, ref Rng rng)
        where T : unmanaged, IBinaryInteger<T>
    {
        if (genes.Length < GeometricSkip.BernoulliThreshold)
        {
            Creep(genes, min, max, step, skip.Rate, ref rng);
            return;
        }
        step = Math.Max(step, 1);
        Rng r = rng;
        if (Unsafe.SizeOf<T>() <= 8)
        {
            ulong lo64 = ToKey64(min), hi64 = ToKey64(max);
            Width64(lo64, hi64);
            for (int i = skip.Next(ref r); i < genes.Length; i += 1 + skip.Next(ref r))
                CreepOne64(ref genes[i], lo64, hi64, step, ref r);
            rng = r;
            return;
        }
        UInt128 lo = ToKey(min), hi = ToKey(max);
        Width(lo, hi);
        for (int i = skip.Next(ref r); i < genes.Length; i += 1 + skip.Next(ref r))
            CreepOne(ref genes[i], lo, hi, step, ref r);
        rng = r;
    }

    /// <summary>Mutates one gene for sure: what the span overloads do to each element they pick. For generated code.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void CreepSingle<T>(ref T gene, T min, T max, int step, ref Rng rng)
        where T : unmanaged, IBinaryInteger<T>
    {
        step = Math.Max(step, 1);
        if (Unsafe.SizeOf<T>() <= 8)
        {
            ulong lo64 = ToKey64(min), hi64 = ToKey64(max);
            Width64(lo64, hi64);
            CreepOne64(ref gene, lo64, hi64, step, ref rng);
            return;
        }
        UInt128 lo = ToKey(min), hi = ToKey(max);
        Width(lo, hi);
        CreepOne(ref gene, lo, hi, step, ref rng);
    }

    /// <inheritdoc cref="CreepSingle"/>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void RandomResetSingle<T>(ref T gene, T min, T max, ref Rng rng)
        where T : unmanaged, IBinaryInteger<T>
    {
        if (Unsafe.SizeOf<T>() <= 8)
        {
            ulong lo64 = ToKey64(min), width64 = Width64(lo64, ToKey64(max));
            gene = FromKey64<T>(lo64 + NextUInt64Range(ref rng, width64));
            return;
        }
        UInt128 lo = ToKey(min), width = Width(lo, ToKey(max));
        gene = FromKey<T>(lo + NextUInt128(ref rng, width));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void CreepOne64<T>(ref T gene, ulong lo, ulong hi, int step, ref Rng rng)
        where T : unmanaged, IBinaryInteger<T>
    {
        ulong s = (ulong)(uint)step;
        ulong d = Math.BigMul(rng.NextUInt64(), s * 2, out _);
        ulong key = Math.Clamp(ToKey64(gene), lo, hi);
        if (d < s)
        {
            ulong delta = d + 1;
            key = key - lo < delta ? lo : key - delta;
        }
        else
        {
            ulong delta = d - s + 1;
            key = hi - key < delta ? hi : key + delta;
        }
        gene = FromKey64<T>(key);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void CreepOne<T>(ref T gene, UInt128 lo, UInt128 hi, int step, ref Rng rng)
        where T : unmanaged, IBinaryInteger<T>
    {
        ulong s = (ulong)(uint)step;
        ulong d = Math.BigMul(rng.NextUInt64(), s * 2, out _);
        UInt128 key = UInt128.Clamp(ToKey(gene), lo, hi);
        if (d < s)
        {
            UInt128 delta = d + 1;
            key = key - lo < delta ? lo : key - delta;
        }
        else
        {
            UInt128 delta = d - s + 1;
            key = hi - key < delta ? hi : key + delta;
        }
        gene = FromKey<T>(key);
    }

    /// <summary>
    /// child = b + round(t·(a − b)) with one random t in [0, 1), in fixed point: t is u/2^32 (u/2^64 for 64- and 128-bit types).
    /// The result stays between the parents.
    /// </summary>
    public static void Arithmetic<T>(ReadOnlySpan<T> a, ReadOnlySpan<T> b, Span<T> child, ref Rng rng)
        where T : unmanaged, IBinaryInteger<T>
    {
        ulong u = rng.NextUInt64();
        if (Unsafe.SizeOf<T>() <= 4)
        {
            // |a − b| < 2^32, so dist·u + 2^31 fits 64 bits and rounds to at most dist. Branchless: the sign of a − b is random.
            ulong u32 = u >> 32;
            int i = 0;
            int len = child.Length;
            if (Avx2.IsSupported && len >= 8 && a.Length >= len && b.Length >= len)
            {
                var vu = Vector256.Create(u32).AsUInt32(); // u in the even dwords, which vpmuludq multiplies
                var half = Vector256.Create(1UL << 31);
                if (typeof(T) == typeof(int))
                {
                    ref int ra = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<T, int>(a));
                    ref int rb = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<T, int>(b));
                    ref int rc = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<T, int>(child));
                    for (; i <= len - 8; i += 8)
                    {
                        var va = Vector256.LoadUnsafe(ref ra, (nuint)i);
                        var vb = Vector256.LoadUnsafe(ref rb, (nuint)i);
                        ArithStepInt32(va, vb, vu, half).StoreUnsafe(ref rc, (nuint)i);
                    }
                }
                else if (typeof(T) == typeof(uint))
                {
                    ref uint ra = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<T, uint>(a));
                    ref uint rb = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<T, uint>(b));
                    ref uint rc = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<T, uint>(child));
                    for (; i <= len - 8; i += 8)
                    {
                        var va = Vector256.LoadUnsafe(ref ra, (nuint)i);
                        var vb = Vector256.LoadUnsafe(ref rb, (nuint)i);
                        var vmax = Avx2.Max(va, vb);
                        var dist = vmax - Avx2.Min(va, vb);
                        var even = (Avx2.Multiply(dist, vu) + half) >>> 32;
                        var odd = Avx2.Multiply((dist.AsUInt64() >>> 32).AsUInt32(), vu) + half;
                        var off = Avx2.Blend(even.AsUInt32(), odd.AsUInt32(), 0b1010_1010);
                        Vector256.ConditionalSelect(Vector256.Equals(vmax, va), vb + off, vb - off).StoreUnsafe(ref rc, (nuint)i);
                    }
                }
                else if (typeof(T) == typeof(short))
                {
                    ref short ra = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<T, short>(a));
                    ref short rb = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<T, short>(b));
                    ref short rc = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<T, short>(child));
                    for (; i <= len - 8; i += 8)
                    {
                        var va = Avx2.ConvertToVector256Int32(Vector128.LoadUnsafe(ref ra, (nuint)i));
                        var vb = Avx2.ConvertToVector256Int32(Vector128.LoadUnsafe(ref rb, (nuint)i));
                        var res = ArithStepInt32(va, vb, vu, half);
                        Sse2.PackSignedSaturate(res.GetLower(), res.GetUpper()).StoreUnsafe(ref rc, (nuint)i);
                    }
                }
                else if (typeof(T) == typeof(ushort))
                {
                    ref ushort ra = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<T, ushort>(a));
                    ref ushort rb = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<T, ushort>(b));
                    ref ushort rc = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<T, ushort>(child));
                    for (; i <= len - 8; i += 8)
                    {
                        var va = Avx2.ConvertToVector256Int32(Vector128.LoadUnsafe(ref ra, (nuint)i));
                        var vb = Avx2.ConvertToVector256Int32(Vector128.LoadUnsafe(ref rb, (nuint)i));
                        var res = ArithStepInt32(va, vb, vu, half);
                        Sse41.PackUnsignedSaturate(res.GetLower(), res.GetUpper()).StoreUnsafe(ref rc, (nuint)i);
                    }
                }
                else if (typeof(T) == typeof(sbyte))
                {
                    ref sbyte ra = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<T, sbyte>(a));
                    ref sbyte rb = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<T, sbyte>(b));
                    ref sbyte rc = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<T, sbyte>(child));
                    for (; i <= len - 16; i += 16)
                    {
                        var a16 = Vector128.LoadUnsafe(ref ra, (nuint)i);
                        var b16 = Vector128.LoadUnsafe(ref rb, (nuint)i);
                        var r0 = ArithStepInt32(Avx2.ConvertToVector256Int32(a16), Avx2.ConvertToVector256Int32(b16), vu, half);
                        var r1 = ArithStepInt32(Avx2.ConvertToVector256Int32(Sse2.ShiftRightLogical128BitLane(a16, 8)), Avx2.ConvertToVector256Int32(Sse2.ShiftRightLogical128BitLane(b16, 8)), vu, half);
                        var s0 = Sse2.PackSignedSaturate(r0.GetLower(), r0.GetUpper());
                        var s1 = Sse2.PackSignedSaturate(r1.GetLower(), r1.GetUpper());
                        Sse2.PackSignedSaturate(s0, s1).StoreUnsafe(ref rc, (nuint)i);
                    }
                    if (i <= len - 8)
                    {
                        var va = Avx2.ConvertToVector256Int32(Vector64.LoadUnsafe(ref ra, (nuint)i).ToVector128Unsafe());
                        var vb = Avx2.ConvertToVector256Int32(Vector64.LoadUnsafe(ref rb, (nuint)i).ToVector128Unsafe());
                        var res = ArithStepInt32(va, vb, vu, half);
                        var s0 = Sse2.PackSignedSaturate(res.GetLower(), res.GetUpper());
                        Sse2.PackSignedSaturate(s0, s0).GetLower().StoreUnsafe(ref rc, (nuint)i);
                        i += 8;
                    }
                }
                else if (typeof(T) == typeof(byte))
                {
                    ref byte ra = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<T, byte>(a));
                    ref byte rb = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<T, byte>(b));
                    ref byte rc = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<T, byte>(child));
                    for (; i <= len - 16; i += 16)
                    {
                        var a16 = Vector128.LoadUnsafe(ref ra, (nuint)i);
                        var b16 = Vector128.LoadUnsafe(ref rb, (nuint)i);
                        var r0 = ArithStepInt32(Avx2.ConvertToVector256Int32(a16), Avx2.ConvertToVector256Int32(b16), vu, half);
                        var r1 = ArithStepInt32(Avx2.ConvertToVector256Int32(Sse2.ShiftRightLogical128BitLane(a16, 8)), Avx2.ConvertToVector256Int32(Sse2.ShiftRightLogical128BitLane(b16, 8)), vu, half);
                        var s0 = Sse2.PackSignedSaturate(r0.GetLower(), r0.GetUpper());
                        var s1 = Sse2.PackSignedSaturate(r1.GetLower(), r1.GetUpper());
                        Sse2.PackUnsignedSaturate(s0, s1).StoreUnsafe(ref rc, (nuint)i);
                    }
                    if (i <= len - 8)
                    {
                        var va = Avx2.ConvertToVector256Int32(Vector64.LoadUnsafe(ref ra, (nuint)i).ToVector128Unsafe());
                        var vb = Avx2.ConvertToVector256Int32(Vector64.LoadUnsafe(ref rb, (nuint)i).ToVector128Unsafe());
                        var res = ArithStepInt32(va, vb, vu, half);
                        var s0 = Sse2.PackSignedSaturate(res.GetLower(), res.GetUpper());
                        Sse2.PackUnsignedSaturate(s0, s0).GetLower().StoreUnsafe(ref rc, (nuint)i);
                        i += 8;
                    }
                }
            }
            for (; i < child.Length; i++)
            {
                long va = IsSigned<T>() ? long.CreateTruncating(a[i]) : (long)ulong.CreateTruncating(a[i]);
                long vb = IsSigned<T>() ? long.CreateTruncating(b[i]) : (long)ulong.CreateTruncating(b[i]);
                long d = va - vb, neg = d >> 63;
                long off = (long)(((ulong)((d ^ neg) - neg) * u32 + (1UL << 31)) >> 32);
                child[i] = T.CreateTruncating(vb + ((off ^ neg) - neg));
            }
            return;
        }
        if (Unsafe.SizeOf<T>() == 8)
        {
            for (int i = 0; i < child.Length; i++)
            {
                ulong ka = ToKey64(a[i]), kb = ToKey64(b[i]);
                ulong neg = 0UL - (ka < kb ? 1UL : 0UL); // branchless: the order of the parents is random
                ulong dist = ((ka - kb) ^ neg) - neg;
                ulong off = Math.BigMul(dist, u, out ulong frac) + (frac >> 63); // round(dist·u / 2^64) ≤ dist
                child[i] = FromKey64<T>(kb + ((off ^ neg) - neg));
            }
            return;
        }
        for (int i = 0; i < child.Length; i++)
        {
            // b + t·(a − b), measured from b towards a in key space.
            UInt128 ka = ToKey(a[i]), kb = ToKey(b[i]);
            UInt128 dist = ka >= kb ? ka - kb : kb - ka;
            // dist·u / 2^64 = upper·u + (lower·u) / 2^64; only the second part has a fraction. Below 2^128, at most dist.
            ulong high = Math.BigMul((ulong)dist, u, out ulong frac);
            UInt128 off = (UInt128)(ulong)(dist >> 64) * u + high + (frac >> 63);
            child[i] = FromKey<T>(ka >= kb ? kb + off : kb - off);
        }
    }

    /// <summary>
    /// Discrete Differential Evolution trial vector with binomial crossover and midpoint boundary repair, rounded to
    /// the nearest integer inside [<paramref name="min"/>, <paramref name="max"/>].
    /// </summary>
    public static void DifferentialTrial<T>(
        ReadOnlySpan<T> target, ReadOnlySpan<T> baseDonor, ReadOnlySpan<T> diffA, ReadOnlySpan<T> diffB,
        Span<T> trial, T min, T max, float scaleFactor, float crossoverRate, bool currentToBase, int forcedIndex, ref Rng rng)
        where T : unmanaged, IBinaryInteger<T>
    {
        Rng r = rng;
        ulong crThreshold = Rng.ChanceThreshold(crossoverRate);
        double f = scaleFactor;
        if (Unsafe.SizeOf<T>() <= 8)
        {
            ulong lo64 = ToKey64(min), width64 = Width64(lo64, ToKey64(max));
            double dWidth = width64;
            for (int i = 0; i < trial.Length; i++)
            {
                if (i == forcedIndex || r.Chance(crThreshold))
                    trial[i] = DifferentialMutant64<T>(target[i], baseDonor[i], diffA[i], diffB[i], lo64, width64, dWidth, f, currentToBase);
                else
                    trial[i] = target[i];
            }
            rng = r;
            return;
        }
        UInt128 lo = ToKey(min), width = Width(lo, ToKey(max));
        double dWidth128 = (double)width;
        for (int i = 0; i < trial.Length; i++)
        {
            if (i == forcedIndex || r.Chance(crThreshold))
                trial[i] = DifferentialMutant128<T>(target[i], baseDonor[i], diffA[i], diffB[i], lo, width, dWidth128, f, currentToBase);
            else
                trial[i] = target[i];
        }
        rng = r;
    }

    /// <summary>Uniform random single integer in [min, max]. For generated code.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static T RandomUniformSingle<T>(T min, T max, ref Rng rng)
        where T : unmanaged, IBinaryInteger<T>
    {
        if (Unsafe.SizeOf<T>() <= 8)
        {
            ulong lo64 = ToKey64(min), width64 = Width64(lo64, ToKey64(max));
            return FromKey64<T>(lo64 + NextUInt64Range(ref rng, width64));
        }
        UInt128 lo = ToKey(min), width = Width(lo, ToKey(max));
        return FromKey<T>(lo + NextUInt128(ref rng, width));
    }

    /// <summary>Single-scalar integer arithmetic crossover. For generated code.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static T ArithmeticSingle<T>(T a, T b, ref Rng rng)
        where T : unmanaged, IBinaryInteger<T>
    {
        ulong u = rng.NextUInt64();
        if (Unsafe.SizeOf<T>() <= 4)
        {
            ulong u32 = u >> 32;
            long va = IsSigned<T>() ? long.CreateTruncating(a) : (long)ulong.CreateTruncating(a);
            long vb = IsSigned<T>() ? long.CreateTruncating(b) : (long)ulong.CreateTruncating(b);
            long d = va - vb, neg = d >> 63;
            long off = (long)(((ulong)((d ^ neg) - neg) * u32 + (1UL << 31)) >> 32);
            return T.CreateTruncating(vb + ((off ^ neg) - neg));
        }
        if (Unsafe.SizeOf<T>() == 8)
        {
            ulong ka = ToKey64(a), kb = ToKey64(b);
            ulong neg = 0UL - (ka < kb ? 1UL : 0UL);
            ulong dist = ((ka - kb) ^ neg) - neg;
            ulong off = Math.BigMul(dist, u, out ulong frac) + (frac >> 63);
            return FromKey64<T>(kb + ((off ^ neg) - neg));
        }
        UInt128 ka128 = ToKey(a), kb128 = ToKey(b);
        UInt128 dist128 = ka128 >= kb128 ? ka128 - kb128 : kb128 - ka128;
        ulong high = Math.BigMul((ulong)dist128, u, out ulong frac128);
        UInt128 off128 = (UInt128)(ulong)(dist128 >> 64) * u + high + (frac128 >> 63);
        return FromKey<T>(ka128 >= kb128 ? kb128 + off128 : kb128 - off128);
    }

    /// <summary>Single-scalar discrete Differential Evolution trial. For generated code.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static T DifferentialTrialSingle<T>(
        T target, T baseDonor, T diffA, T diffB, T min, T max,
        float scaleFactor, float crossoverRate, bool currentToBase, bool force, ref Rng rng)
        where T : unmanaged, IBinaryInteger<T>
        => DifferentialTrialSingle(target, baseDonor, diffA, diffB, min, max, scaleFactor, Rng.ChanceThreshold(crossoverRate), currentToBase, force, ref rng);

    /// <summary>Single-scalar discrete Differential Evolution trial with precomputed crossover threshold. For generated code.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static T DifferentialTrialSingle<T>(
        T target, T baseDonor, T diffA, T diffB, T min, T max,
        float scaleFactor, ulong crThreshold, bool currentToBase, bool force, ref Rng rng)
        where T : unmanaged, IBinaryInteger<T>
    {
        if (!force && !rng.Chance(crThreshold))
            return target;
        if (Unsafe.SizeOf<T>() <= 8)
        {
            ulong lo64 = ToKey64(min), width64 = Width64(lo64, ToKey64(max));
            return DifferentialMutant64<T>(target, baseDonor, diffA, diffB, lo64, width64, width64, scaleFactor, currentToBase);
        }
        UInt128 lo = ToKey(min), width = Width(lo, ToKey(max));
        return DifferentialMutant128<T>(target, baseDonor, diffA, diffB, lo, width, (double)width, scaleFactor, currentToBase);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static T DifferentialMutant64<T>(T target, T baseDonor, T diffA, T diffB, ulong lo, ulong width, double dWidth, double f, bool currentToBase)
        where T : unmanaged, IBinaryInteger<T>
    {
        if (width == 0) return FromKey64<T>(lo);
        ulong kx = ToKey64(target), kb = ToKey64(baseDonor), ka = ToKey64(diffA), kc = ToKey64(diffB);
        double x = kx >= lo ? (double)(kx - lo) : -(double)(lo - kx);
        double b = kb >= lo ? (double)(kb - lo) : -(double)(lo - kb);
        double a = ka >= lo ? (double)(ka - lo) : -(double)(lo - ka);
        double c = kc >= lo ? (double)(kc - lo) : -(double)(lo - kc);
        double v = currentToBase ? x + f * (b - x) + f * (a - c) : b + f * (a - c);
        if (v < 0.0) v = Math.Clamp(x, 0.0, dWidth) * 0.5;
        else if (v > dWidth) v = (dWidth + Math.Clamp(x, 0.0, dWidth)) * 0.5;
        double rounded = Math.Round(v, MidpointRounding.AwayFromZero);
        ulong offset = rounded <= 0.0 ? 0UL : rounded >= dWidth ? width : (ulong)rounded;
        if (offset > width) offset = width;
        return FromKey64<T>(lo + offset);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static T DifferentialMutant128<T>(T target, T baseDonor, T diffA, T diffB, UInt128 lo, UInt128 width, double dWidth, double f, bool currentToBase)
        where T : unmanaged, IBinaryInteger<T>
    {
        if (width == 0) return FromKey<T>(lo);
        UInt128 kx = ToKey(target), kb = ToKey(baseDonor), ka = ToKey(diffA), kc = ToKey(diffB);
        double x = kx >= lo ? (double)(kx - lo) : -(double)(lo - kx);
        double b = kb >= lo ? (double)(kb - lo) : -(double)(lo - kb);
        double a = ka >= lo ? (double)(ka - lo) : -(double)(lo - ka);
        double c = kc >= lo ? (double)(kc - lo) : -(double)(lo - kc);
        double v = currentToBase ? x + f * (b - x) + f * (a - c) : b + f * (a - c);
        if (v < 0.0) v = Math.Clamp(x, 0.0, dWidth) * 0.5;
        else if (v > dWidth) v = (dWidth + Math.Clamp(x, 0.0, dWidth)) * 0.5;
        double rounded = Math.Round(v, MidpointRounding.AwayFromZero);
        UInt128 offset = rounded <= 0.0 ? UInt128.Zero : rounded >= dWidth ? width : (UInt128)rounded;
        if (offset > width) offset = width;
        return FromKey<T>(lo + offset);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<int> ArithStepInt32(Vector256<int> va, Vector256<int> vb, Vector256<uint> vu, Vector256<ulong> half)
    {
        var dist = (Avx2.Max(va, vb) - Avx2.Min(va, vb)).AsUInt32(); // |a − b|, exact as unsigned
        var even = (Avx2.Multiply(dist, vu) + half) >>> 32;
        var odd = Avx2.Multiply((dist.AsUInt64() >>> 32).AsUInt32(), vu) + half;
        var off = Avx2.Blend(even.AsInt32(), odd.AsInt32(), 0b1010_1010);
        var neg = Avx2.CompareGreaterThan(vb, va); // all ones where a < b
        return vb + ((off ^ neg) - neg);
    }

    private const ulong SignFlip64 = 1UL << 63;
    private static readonly UInt128 SignFlip = UInt128.One << 127;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsSigned<T>() where T : IBinaryInteger<T> => T.IsNegative(T.AllBitsSet);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong ToKey64<T>(T x) where T : IBinaryInteger<T>
        => IsSigned<T>() ? (ulong)long.CreateTruncating(x) ^ SignFlip64 : ulong.CreateTruncating(x);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static T FromKey64<T>(ulong key) where T : IBinaryInteger<T>
        => IsSigned<T>() ? T.CreateTruncating((long)(key ^ SignFlip64)) : T.CreateTruncating(key);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong Width64(ulong lo, ulong hi)
    {
        if (hi < lo) ThrowInvalidRange();
        return hi - lo;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong NextUInt64Range(ref Rng rng, ulong width)
        => width == ulong.MaxValue ? rng.NextUInt64() : Math.BigMul(rng.NextUInt64(), width + 1, out _);

    /// <summary>Order-preserving map to an unsigned 128-bit key (offset binary for signed types).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static UInt128 ToKey<T>(T x) where T : IBinaryInteger<T>
        => IsSigned<T>() ? (UInt128)Int128.CreateTruncating(x) ^ SignFlip : UInt128.CreateTruncating(x);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static T FromKey<T>(UInt128 key) where T : IBinaryInteger<T>
        => IsSigned<T>() ? T.CreateTruncating((Int128)(key ^ SignFlip)) : T.CreateTruncating(key);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static UInt128 Width(UInt128 lo, UInt128 hi)
    {
        if (hi < lo) ThrowInvalidRange();
        return hi - lo;
    }

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowInvalidRange() => throw new ArgumentOutOfRangeException("max", "max must not be less than min.");

    /// <summary>Uniform in [0, width] (both inclusive).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static UInt128 NextUInt128(ref Rng rng, UInt128 width)
    {
        if (width <= ulong.MaxValue) return NextUInt64Range(ref rng, (ulong)width);
        // Only reachable for 128-bit element types: rejection sampling on the smallest covering mask.
        UInt128 mask = UInt128.MaxValue >> (int)UInt128.LeadingZeroCount(width);
        while (true)
        {
            UInt128 r = new UInt128(rng.NextUInt64(), rng.NextUInt64()) & mask;
            if (r <= width) return r;
        }
    }
}
