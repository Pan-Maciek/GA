using System.Runtime.CompilerServices;

namespace GA;

/// <summary>
/// Operators for the packed bit lane. Every operator works on the bit range
/// [offset, offset + count) and leaves the other bits of the touched words alone.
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
        var skip = new GeometricSkip(rate);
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
        Splice(a, b, child, offset, offset + p, offset + count);   // [offset,p) from a, rest from b
        Splice(b, a, child, offset + p, offset + q, offset + count); // [p,q) from b, rest from a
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
        return count == 64 ? v : v & ((1UL << count) - 1);
    }

    public static void Write(Span<ulong> bits, int offset, int count, ulong value)
    {
        int w = offset >> 6, sh = offset & 63;
        ulong mask = count == 64 ? ~0UL : (1UL << count) - 1;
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
        return min + (max - min) * T.CreateTruncating(t);
    }

    public static void EncodeReal<T>(Span<ulong> bits, int offset, int count, T min, T max, bool gray, T value)
        where T : unmanaged, System.Numerics.IBinaryFloatingPointIeee754<T>
    {
        double t = Math.Clamp(double.CreateTruncating((value - min) / (max - min)), 0.0, 1.0);
        ulong raw = (ulong)Math.Round(t * MaxValue(count));
        Write(bits, offset, count, gray ? ToGray(raw) : raw);
    }

    public static long DecodeInteger(ReadOnlySpan<ulong> bits, int offset, int count, long min, long max, bool gray)
    {
        ulong raw = Read(bits, offset, count);
        if (gray) raw = FromGray(raw);
        return min + (long)Math.Round(raw * (double)(max - min) / MaxValue(count));
    }

    public static void EncodeInteger(Span<ulong> bits, int offset, int count, long min, long max, bool gray, long value)
    {
        value = Math.Clamp(value, min, max);
        ulong raw = max == min ? 0 : (ulong)Math.Round((value - min) * (double)MaxValue(count) / (max - min));
        Write(bits, offset, count, gray ? ToGray(raw) : raw);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong MaxValue(int count) => count == 64 ? ulong.MaxValue : (1UL << count) - 1;
}
