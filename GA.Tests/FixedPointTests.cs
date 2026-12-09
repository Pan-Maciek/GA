using System.Numerics;

namespace GA.Tests;

/// <summary>The integer-only paths that replaced double arithmetic and divisions: chance thresholds, integer blend, integer codec.</summary>
public class FixedPointTests
{
    [Theory]
    [InlineData(0.0)]
    [InlineData(-0.5)]
    [InlineData(double.NaN)]
    [InlineData(1.0)]
    [InlineData(1.5)]
    [InlineData(0.3)]
    [InlineData(0.05000000074505806)] // 0.05f
    [InlineData(1e-300)]
    [InlineData(1.1102230246251565e-16)] // 2^-53: exactly one k (0) succeeds
    [InlineData(0.9999999999999999)]
    public void Chance_agrees_with_NextDouble(double p)
    {
        ulong threshold = Rng.ChanceThreshold(p);
        var a = new Rng(5);
        var b = new Rng(5);
        for (int i = 0; i < 20_000; i++) Assert.Equal(a.NextDouble() < p, b.Chance(threshold));
    }

    [Fact]
    public void Chance_threshold_is_exact_at_every_boundary()
    {
        // k succeeds iff k·2^-53 < p: check the integers around p·2^53 for awkward p.
        var rng = new Rng(6);
        for (int i = 0; i < 5000; i++)
        {
            double p = i % 2 == 0 ? rng.NextDouble() : rng.NextFloat();
            ulong t = Rng.ChanceThreshold(p);
            Assert.True(t == 0 || (t - 1) * (1.0 / (1UL << 53)) < p);
            Assert.False(t * (1.0 / (1UL << 53)) < p);
        }
    }

    [Fact]
    public void Arithmetic_matches_fixed_point_reference()
    {
        Check<byte>(32); Check<sbyte>(32); Check<short>(32); Check<ushort>(32);
        Check<int>(32); Check<uint>(32); Check<long>(64); Check<ulong>(64);
        Check<Int128>(64); Check<UInt128>(64);

        static void Check<T>(int fractionBits) where T : unmanaged, IBinaryInteger<T>, IMinMaxValue<T>
        {
            var rng = new Rng(7);
            for (int length = 1; length <= 13; length++) // the int vector path takes 4 at a time; the rest is the scalar tail
            {
                var a = new T[length];
                var b = new T[length];
                var child = new T[length];
                for (int trial = 0; trial < 200; trial++)
                {
                    for (int i = 0; i < length; i++)
                    {
                        bool extreme = rng.NextInt(4) == 0;
                        a[i] = extreme ? (rng.NextInt(2) == 0 ? T.MinValue : T.MaxValue) : Random<T>(ref rng);
                        b[i] = extreme && rng.NextInt(2) == 0 ? (rng.NextInt(2) == 0 ? T.MaxValue : T.MinValue) : Random<T>(ref rng);
                    }
                    var probe = rng;
                    ulong u = probe.NextUInt64();
                    BigInteger t = fractionBits == 32 ? u >> 32 : u;
                    IntegerOperators.Arithmetic<T>(a, b, child, ref rng);
                    for (int i = 0; i < length; i++)
                    {
                        BigInteger va = BigInteger.CreateTruncating(a[i]), vb = BigInteger.CreateTruncating(b[i]);
                        BigInteger dist = BigInteger.Abs(va - vb);
                        BigInteger off = (dist * t + (BigInteger.One << (fractionBits - 1))) >> fractionBits;
                        BigInteger expected = va >= vb ? vb + off : vb - off;
                        Assert.Equal(expected, BigInteger.CreateTruncating(child[i]));
                    }
                }
            }
        }

        static T Random<T>(ref Rng rng) where T : unmanaged, IBinaryInteger<T>
            => T.CreateTruncating(new UInt128(rng.NextUInt64(), rng.NextUInt64()));
    }

    [Fact]
    public void EncodeInteger_writes_the_first_code_of_the_run()
    {
        var rng = new Rng(8);
        // Powers of two (also the whole 64-bit range), and not; codes narrower and wider than the range.
        (ulong Min, ulong Max)[] ranges =
        [
            (0, 1), (0, 255), (10, 109), (3, 1026), (0, (1UL << 40) - 1), (5, 5_000_000_000), (0, ulong.MaxValue),
            (0, ulong.MaxValue - 1), (1UL << 63, ulong.MaxValue), (7, (1UL << 62) + 11),
        ];
        var bits = new ulong[2];
        foreach (var (min, max) in ranges)
        {
            for (int count = 1; count <= 64; count++)
            {
                UInt128 width = max - min, values = width + 1;
                for (int trial = 0; trial < 64; trial++)
                {
                    ulong step = trial switch { 0 => 0, 1 => max - min, _ => (ulong)(rng.NextUInt64() % values) };
                    ulong value = min + step;
                    UInt128 first = (((UInt128)step << count) + width) / values;
                    ulong expected = (ulong)UInt128.Min(first, ulong.MaxValue >> (64 - count));
                    bits[0] = bits[1] = 0;
                    BitCodec.EncodeInteger(bits, 3, count, min, max, false, value);
                    Assert.Equal(expected, BitCodec.Read(bits, 3, count));
                    if (values <= UInt128.One << count) // every value has a code
                        Assert.Equal(value, BitCodec.DecodeInteger(bits, 3, count, min, max, false));
                }
            }
        }
    }

    [Fact]
    public void DecodeReal_is_monotone_and_hits_both_ends()
    {
        var bits = new ulong[1];
        foreach (int count in new[] { 1, 7, 16, 23 })
        {
            float previous = float.NegativeInfinity;
            for (ulong raw = 0; raw <= ulong.MaxValue >> (64 - count); raw += Math.Max(1UL, (ulong.MaxValue >> (64 - count)) / 5000))
            {
                BitCodec.Write(bits, 0, count, raw);
                float x = BitCodec.DecodeReal(bits, 0, count, -2.5f, 7f, false);
                Assert.InRange(x, -2.5f, 7f);
                Assert.True(x >= previous);
                previous = x;
            }
            BitCodec.Write(bits, 0, count, 0);
            Assert.Equal(-2.5f, BitCodec.DecodeReal(bits, 0, count, -2.5f, 7f, false));
            BitCodec.Write(bits, 0, count, ulong.MaxValue);
            Assert.Equal(7f, BitCodec.DecodeReal(bits, 0, count, -2.5f, 7f, false));
        }
    }

    [Fact]
    public void EncodeReal_round_trips_every_code()
    {
        var bits = new ulong[1];
        foreach (bool gray in new[] { false, true })
        {
            for (ulong raw = 0; raw < 1 << 12; raw++)
            {
                BitCodec.Write(bits, 0, 12, gray ? BitCodec.ToGray(raw) : raw);
                double x = BitCodec.DecodeReal(bits, 0, 12, -3.5, 12.25, gray);
                bits[0] = 0;
                BitCodec.EncodeReal(bits, 0, 12, -3.5, 12.25, gray, x);
                ulong back = BitCodec.Read(bits, 0, 12);
                Assert.Equal(raw, gray ? BitCodec.FromGray(back) : back);
            }
        }
    }
}
