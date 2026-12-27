
namespace GA;

/// <summary>Encodes scalar values as fixed-point (optionally Gray-coded) bit strings.</summary>
public static class BitCodec
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong Read(ReadOnlySpan<ulong> bits, int offset, int count)
    {
        int w = offset >> 6, sh = offset & 63;
        ulong v = bits[w] >> sh;
        if (sh + count > 64) v |= bits[w + 1] << (64 - sh);
        return v & MaxValue(count);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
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

    /// <summary>Reads a bit-packed enum index, mapping out-of-range bit patterns to 0.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong ReadBounded(ReadOnlySpan<ulong> bits, int offset, int count, ulong memberCount)
    {
        ulong raw = Read(bits, offset, count);
        return raw < memberCount ? raw : 0;
    }

    /// <summary>Writes a contiguous 0..memberCount-1 enum value, rejecting undeclared values.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void WriteBounded<TEnum>(Span<ulong> bits, int offset, int count, ulong raw, ulong memberCount, TEnum value, string typeName, string geneName)
    {
        if (raw >= memberCount) ThrowUndeclaredEnum(value, typeName, geneName);
        Write(bits, offset, count, raw);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowUndeclaredEnum<TEnum>(TEnum value, string typeName, string geneName) =>
        throw new ArgumentOutOfRangeException("value", value, $"{typeName} gene '{geneName}' only accepts declared values.");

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

    /// <remarks>
    /// Inlined, so with the constant bit count and bounds of a generated accessor the scale folds into one constant: decoding is
    /// a multiply, not a division.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static T DecodeReal<T>(ReadOnlySpan<ulong> bits, int offset, int count, T min, T max, bool gray)
        where T : unmanaged, IBinaryFloatingPointIeee754<T>
    {
        ulong raw = Read(bits, offset, count);
        if (gray) raw = FromGray(raw);
        double t = ToDouble(raw, count) * (1.0 / MaxValue(count)); // may round to just above 1 for the last code: ToDomain clamps
        return RealOperators.ToDomain(RealOperators.Lerp(double.CreateTruncating(min), double.CreateTruncating(max), t), min, max);
    }

    /// <summary>Writes the code nearest to <paramref name="value"/>, clamped to [min, max]; NaN encodes as min.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void EncodeReal<T>(Span<ulong> bits, int offset, int count, T min, T max, bool gray, T value)
        where T : unmanaged, IBinaryFloatingPointIeee754<T>
    {
        double lo = double.CreateTruncating(min), hi = double.CreateTruncating(max), v = double.CreateTruncating(value);
        double top = MaxValue(count);
        // Halved so the width cannot overflow. The comparison is false for an empty domain and NaN bounds.
        double code = hi > lo ? (v * 0.5 - lo * 0.5) * (top / (hi * 0.5 - lo * 0.5)) : 0;
        code = Math.Min(double.MaxNumber(code, 0), top); // MaxNumber: NaN becomes 0
        code = Math.Round(code);
        ulong raw = count < 64 ? (ulong)(long)code : code >= top ? ulong.MaxValue : (ulong)code;
        Write(bits, offset, count, gray ? ToGray(raw) : raw);
    }

    /// <summary>
    /// Splits the 2^count codes into one run of consecutive codes per value of [min, max], with lengths that differ by at
    /// most one, so random bits give every value (almost) the same chance. With fewer codes than values, some values
    /// (always including max) are unreachable.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static T DecodeInteger<T>(ReadOnlySpan<ulong> bits, int offset, int count, T min, T max, bool gray)
        where T : unmanaged, IBinaryInteger<T>
    {
        ulong raw = Read(bits, offset, count);
        if (gray) raw = FromGray(raw);
        if (max <= min) return min;
        ulong step = (ulong)(((UInt128)raw * Distance(min, max) + raw) >> count); // raw * values / 2^count
        return T.CreateTruncating(unchecked(ulong.CreateTruncating(min) + step));
    }

    /// <summary>Writes the first code of the value's run; see <see cref="DecodeInteger"/>.</summary>
    /// <remarks>
    /// The first code is ⌈step·2^count / values⌉. A power-of-two number of values makes it a shift. Otherwise, when
    /// step·2^count fits 64 bits, it is a 64-bit division by the constant number of values of a generated setter, which the
    /// JIT turns into a multiply; only wider codes of wide ranges divide 128-bit numbers.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void EncodeInteger<T>(Span<ulong> bits, int offset, int count, T min, T max, bool gray, T value)
        where T : unmanaged, IBinaryInteger<T>
    {
        ulong raw = 0;
        if (max > min)
        {
            ulong width = Distance(min, max), step = Distance(min, T.Clamp(value, min, max)), values = width + 1; // 0: 2^64
            if ((values & width) == 0)
            {
                int log = values == 0 ? 64 : BitOperations.TrailingZeroCount(values);
                if (count >= log) raw = step << (count - log);
                else
                {
                    int shift = log - count; // ⌈step / 2^shift⌉ without overflowing step + 2^shift − 1
                    raw = (step >> shift) + ((step & ((1UL << shift) - 1)) != 0 ? 1UL : 0);
                }
            }
            else if (count < BitOperations.LeadingZeroCount(width))
                raw = ((step << count) + width) / values; // step ≤ width < 2^(63 − count): no overflow
            else
                raw = (ulong)UInt128.Min((((UInt128)step << count) + width) / values, MaxValue(count));
            raw = Math.Min(raw, MaxValue(count)); // only exceeded with fewer codes than values
        }
        Write(bits, offset, count, gray ? ToGray(raw) : raw);
    }

    /// <summary><paramref name="raw"/> as a double: one instruction below 2^63, where the signed conversion is exact.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static double ToDouble(ulong raw, int count) => count < 64 ? (long)raw : (double)raw;

    /// <summary>to - from for from &lt;= to, also when it overflows a signed type.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong Distance<T>(T from, T to) where T : unmanaged, IBinaryInteger<T>
        => unchecked(ulong.CreateTruncating(to) - ulong.CreateTruncating(from));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong MaxValue(int count) => ulong.MaxValue >> (64 - count);
}
