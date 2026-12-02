using System.Runtime.CompilerServices;

namespace GA;

/// <summary>
/// Operators for the packed bit block. Every operator works on the bit range
/// [offset, offset + count) and leaves the other bits of the touched words alone.
/// Crossovers are alias-safe: <c>child</c> may be the same memory as <c>a</c> or <c>b</c>.
/// </summary>
public static class BitOperators
{
    public static void Randomize(Span<ulong> bits, int offset, int count, ref Rng rng)
    {
        for (int w = offset >> 6, end = offset + count; count > 0 && w <= (end - 1) >> 6; w++)
        {
            ulong m = RangeMask(w, offset, end);
            bits[w] = (bits[w] & ~m) | (rng.NextUInt64() & m);
        }
    }

    /// <summary>Flips each bit independently with probability <paramref name="rate"/>.</summary>
    public static void Flip(Span<ulong> bits, int offset, int count, float rate, ref Rng rng)
    {
        if (count < GeometricSkip.BernoulliThreshold)
        {
            for (int p = offset, end = offset + count; p < end; p++)
                if (rng.NextDouble() < rate) bits[p >> 6] ^= 1UL << (p & 63);
            return;
        }
        Flip(bits, offset, count, new GeometricSkip(rate), ref rng);
    }

    /// <summary>Flips each bit independently using a precomputed <see cref="GeometricSkip"/>.</summary>
    public static void Flip(Span<ulong> bits, int offset, int count, GeometricSkip skip, ref Rng rng)
    {
        if (count < GeometricSkip.BernoulliThreshold)
        {
            float rate = skip.Rate;
            for (int p = offset, end = offset + count; p < end; p++)
                if (rng.NextDouble() < rate) bits[p >> 6] ^= 1UL << (p & 63);
            return;
        }
        for (int i = skip.Next(ref rng); i < count; i += 1 + skip.Next(ref rng))
        {
            int p = offset + i;
            bits[p >> 6] ^= 1UL << (p & 63);
        }
    }

    public static void Uniform(ReadOnlySpan<ulong> a, ReadOnlySpan<ulong> b, Span<ulong> child, int offset, int count, ref Rng rng)
    {
        for (int w = offset >> 6, end = offset + count; count > 0 && w <= (end - 1) >> 6; w++)
        {
            ulong m = RangeMask(w, offset, end);
            ulong pick = rng.NextUInt64();
            ulong mixed = (a[w] & pick) | (b[w] & ~pick);
            child[w] = (child[w] & ~m) | (mixed & m);
        }
    }

    public static void SinglePoint(ReadOnlySpan<ulong> a, ReadOnlySpan<ulong> b, Span<ulong> child, int offset, int count, ref Rng rng)
    {
        int cut = offset + rng.NextInt(count + 1);
        Splice(a, b, child, offset, cut, offset + count);
    }

    public static void TwoPoint(ReadOnlySpan<ulong> a, ReadOnlySpan<ulong> b, Span<ulong> child, int offset, int count, ref Rng rng)
    {
        int p = rng.NextInt(count + 1), q = rng.NextInt(count + 1);
        if (p > q) (p, q) = (q, p);
        // [offset, offset+p) and [offset+q, end) from a, [offset+p, offset+q) from b; each word written once.
        int end = offset + count, from = offset + p, to = offset + q;
        for (int w = offset >> 6; count > 0 && w <= (end - 1) >> 6; w++)
        {
            ulong m = RangeMask(w, offset, end);
            ulong fromB = RangeMask(w, from, to);
            child[w] = (child[w] & ~m) | (a[w] & m & ~fromB) | (b[w] & fromB);
        }
    }

    /// <summary>Bits [start, cut) from <paramref name="a"/>, [cut, end) from <paramref name="b"/>.</summary>
    private static void Splice(ReadOnlySpan<ulong> a, ReadOnlySpan<ulong> b, Span<ulong> child, int start, int cut, int end)
    {
        for (int w = start >> 6; end > start && w <= (end - 1) >> 6; w++)
        {
            ulong m = RangeMask(w, start, end);
            ulong fromA = m & RangeMask(w, start, cut);
            child[w] = (child[w] & ~m) | (a[w] & fromA) | (b[w] & m & ~fromA);
        }
    }

    /// <summary>Mask of the bits of word <paramref name="w"/> that fall within [start, end).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static ulong RangeMask(int w, int start, int end)
    {
        int lo = Math.Max(start - (w << 6), 0);
        int hi = Math.Min(end - (w << 6), 64);
        if (hi <= lo) return 0;
        ulong upper = hi == 64 ? ~0UL : (1UL << hi) - 1;
        return upper & ~((1UL << lo) - 1);
    }
}

/// <summary>Encodes scalar values as fixed-point (optionally Gray-coded) bit strings.</summary>
public static class BitCodec
{
    public static ulong Read(ReadOnlySpan<ulong> bits, int offset, int count)
    {
        int w = offset >> 6, sh = offset & 63;
        ulong v = bits[w] >> sh;
        if (sh + count > 64) v |= bits[w + 1] << (64 - sh);
        return v & MaxValue(count);
    }

    public static void Write(Span<ulong> bits, int offset, int count, ulong value)
    {
        int w = offset >> 6, sh = offset & 63;
        ulong mask = MaxValue(count);
        value &= mask;
        bits[w] = (bits[w] & ~(mask << sh)) | (value << sh);
        if (sh + count > 64)
        {
            int rem = 64 - sh;
            ulong hiMask = mask >> rem;
            bits[w + 1] = (bits[w + 1] & ~hiMask) | (value >> rem);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong ToGray(ulong v) => v ^ (v >> 1);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong FromGray(ulong g)
    {
        g ^= g >> 1;
        g ^= g >> 2;
        g ^= g >> 4;
        g ^= g >> 8;
        g ^= g >> 16;
        g ^= g >> 32;
        return g;
    }

    public static T DecodeReal<T>(ReadOnlySpan<ulong> bits, int offset, int count, T min, T max, bool gray)
        where T : unmanaged, System.Numerics.IBinaryFloatingPointIeee754<T>
    {
        ulong raw = Read(bits, offset, count);
        if (gray) raw = FromGray(raw);
        double t = raw / (double)MaxValue(count);
        return RealOperators.ToDomain(RealOperators.Lerp(double.CreateTruncating(min), double.CreateTruncating(max), t), min, max);
    }

    public static void EncodeReal<T>(Span<ulong> bits, int offset, int count, T min, T max, bool gray, T value)
        where T : unmanaged, System.Numerics.IBinaryFloatingPointIeee754<T>
    {
        double lo = double.CreateTruncating(min), hi = double.CreateTruncating(max), v = double.CreateTruncating(value);
        double t = 0;
        if (hi > lo) // also false for min == max and NaN bounds, which would give 0 / 0
        {
            double width = hi - lo;
            t = double.IsFinite(width) ? (v - lo) / width : (v * 0.5 - lo * 0.5) / (hi * 0.5 - lo * 0.5);
            t = double.IsNaN(t) ? 0 : Math.Clamp(t, 0.0, 1.0);
        }
        ulong raw = (ulong)Math.Round(t * MaxValue(count));
        Write(bits, offset, count, gray ? ToGray(raw) : raw);
    }

    private const int DoubleBits = 52; // codes up to this size are scaled in double, wider ones in exact 128-bit arithmetic

    public static T DecodeInteger<T>(ReadOnlySpan<ulong> bits, int offset, int count, T min, T max, bool gray)
        where T : unmanaged, System.Numerics.IBinaryInteger<T>
    {
        ulong raw = Read(bits, offset, count);
        if (gray) raw = FromGray(raw);
        if (max <= min) return min;
        ulong width = Distance(min, max), steps = MaxValue(count), step;
        if (count <= DoubleBits)
        {
            double scaled = Math.Round(raw * (double)width / steps);
            step = scaled >= width ? width : (ulong)scaled;
        }
        else
        {
            step = Scale(raw, width, steps);
        }
        return T.CreateTruncating(unchecked(ulong.CreateTruncating(min) + step));
    }

    public static void EncodeInteger<T>(Span<ulong> bits, int offset, int count, T min, T max, bool gray, T value)
        where T : unmanaged, System.Numerics.IBinaryInteger<T>
    {
        ulong raw = 0;
        if (max > min)
        {
            ulong step = Distance(min, T.Clamp(value, min, max)), width = Distance(min, max), steps = MaxValue(count);
            raw = count <= DoubleBits ? (ulong)Math.Round((double)step * steps / width) : Scale(step, steps, width);
        }
        Write(bits, offset, count, gray ? ToGray(raw) : raw);
    }

    /// <summary>to - from for from &lt;= to, also when it overflows a signed type.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong Distance<T>(T from, T to) where T : unmanaged, System.Numerics.IBinaryInteger<T>
        => unchecked(ulong.CreateTruncating(to) - ulong.CreateTruncating(from));

    /// <summary>value * numerator / denominator, rounded to nearest; value &lt;= denominator, so the result fits.</summary>
    private static ulong Scale(ulong value, ulong numerator, ulong denominator) =>
        numerator == denominator ? value : (ulong)(((UInt128)value * numerator + denominator / 2) / denominator);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong MaxValue(int count) => count == 64 ? ulong.MaxValue : (1UL << count) - 1;
}
