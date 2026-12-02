
namespace GA;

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
            bits[w + 1] = (bits[w + 1] & ~(mask >> rem)) | (value >> rem);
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
        where T : unmanaged, IBinaryFloatingPointIeee754<T>
    {
        ulong raw = Read(bits, offset, count);
        if (gray) raw = FromGray(raw);
        double t = raw / (double)MaxValue(count);
        return RealOperators.ToDomain(RealOperators.Lerp(double.CreateTruncating(min), double.CreateTruncating(max), t), min, max);
    }

    public static void EncodeReal<T>(Span<ulong> bits, int offset, int count, T min, T max, bool gray, T value)
        where T : unmanaged, IBinaryFloatingPointIeee754<T>
    {
        double lo = double.CreateTruncating(min), hi = double.CreateTruncating(max), v = double.CreateTruncating(value);
        // Halved so the width cannot overflow. The comparison is false for an empty domain and NaN bounds; a NaN value encodes as min.
        double t = hi > lo ? (v * 0.5 - lo * 0.5) / (hi * 0.5 - lo * 0.5) : 0;
        t = Math.Min(double.MaxNumber(t, 0), 1);
        ulong raw = (ulong)Math.Round(t * MaxValue(count));
        Write(bits, offset, count, gray ? ToGray(raw) : raw);
    }

    public static T DecodeInteger<T>(ReadOnlySpan<ulong> bits, int offset, int count, T min, T max, bool gray)
        where T : unmanaged, IBinaryInteger<T>
    {
        ulong raw = Read(bits, offset, count);
        if (gray) raw = FromGray(raw);
        if (max <= min) return min;
        ulong step = Scale(raw, Distance(min, max), MaxValue(count));
        return T.CreateTruncating(unchecked(ulong.CreateTruncating(min) + step));
    }

    public static void EncodeInteger<T>(Span<ulong> bits, int offset, int count, T min, T max, bool gray, T value)
        where T : unmanaged, IBinaryInteger<T>
    {
        ulong raw = max > min ? Scale(Distance(min, T.Clamp(value, min, max)), MaxValue(count), Distance(min, max)) : 0;
        Write(bits, offset, count, gray ? ToGray(raw) : raw);
    }

    /// <summary>to - from for from &lt;= to, also when it overflows a signed type.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong Distance<T>(T from, T to) where T : unmanaged, IBinaryInteger<T>
        => unchecked(ulong.CreateTruncating(to) - ulong.CreateTruncating(from));

    /// <summary>value * numerator / denominator, rounded to nearest; value &lt;= denominator, so the result fits.</summary>
    private static ulong Scale(ulong value, ulong numerator, ulong denominator) =>
        numerator == denominator ? value : (ulong)(((UInt128)value * numerator + denominator / 2) / denominator);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong MaxValue(int count) => ulong.MaxValue >> (64 - count);
}
