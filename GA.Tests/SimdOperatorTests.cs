using System.Numerics;

namespace GA.Tests;

/// <summary>The vectorized kernels: ranges, betweenness, distribution and bounds checks.</summary>
public class SimdOperatorTests
{
    private static void UniformStaysInRangeAndCoversIt<T>(T min, T max) where T : unmanaged, IBinaryInteger<T>
    {
        var rng = new Rng(1);
        var genes = new T[4099]; // the odd length leaves a scalar tail
        IntegerOperators.RandomUniform<T>(genes, min, max, ref rng);
        Assert.All(genes, g => Assert.True(g >= min && g <= max, $"{g} outside [{min}, {max}]"));
        double mid = (double.CreateTruncating(min) + double.CreateTruncating(max)) / 2;
        double width = double.CreateTruncating(max) - double.CreateTruncating(min);
        Assert.InRange(genes.Average(double.CreateTruncating), mid - 0.03 * width, mid + 0.03 * width);
    }

    [Fact]
    public void Integer_uniform_over_every_type()
    {
        UniformStaysInRangeAndCoversIt<byte>(10, 200);
        UniformStaysInRangeAndCoversIt<byte>(0, 255);
        UniformStaysInRangeAndCoversIt<sbyte>(-100, 100);
        UniformStaysInRangeAndCoversIt<short>(-500, 500);
        UniformStaysInRangeAndCoversIt<short>(short.MinValue, short.MaxValue - 1);
        UniformStaysInRangeAndCoversIt<ushort>(5, 60000);
        UniformStaysInRangeAndCoversIt<int>(-1000, 1000);
        UniformStaysInRangeAndCoversIt<int>(int.MinValue, int.MaxValue);
        UniformStaysInRangeAndCoversIt<int>(int.MinValue, 1_000_000_000);
        UniformStaysInRangeAndCoversIt<uint>(7, 100);
        UniformStaysInRangeAndCoversIt<long>(long.MinValue, long.MaxValue);
    }

    private static void ArithmeticStaysBetweenParents<T>(T min, T max) where T : unmanaged, IBinaryInteger<T>
    {
        var rng = new Rng(2);
        T[] a = new T[61], b = new T[61], child = new T[61];
        for (int round = 0; round < 200; round++)
        {
            IntegerOperators.RandomUniform<T>(a, min, max, ref rng);
            IntegerOperators.RandomUniform<T>(b, min, max, ref rng);
            var replay = rng;
            IntegerOperators.Arithmetic<T>(a, b, child, ref rng);
            for (int i = 0; i < child.Length; i++)
                Assert.InRange(child[i], T.Min(a[i], b[i]), T.Max(a[i], b[i]));
            // The vector lanes must compute what the scalar tail does: same weight, one element at a time.
            for (int i = 0; i < child.Length; i++)
            {
                var one = replay;
                var single = new T[1];
                IntegerOperators.Arithmetic<T>(a.AsSpan(i, 1), b.AsSpan(i, 1), single, ref one);
                Assert.Equal(single[0], child[i]);
            }
        }
    }

    [Fact]
    public void Integer_arithmetic_matches_scalar_for_every_vectorized_type()
    {
        ArithmeticStaysBetweenParents<byte>(0, 255);
        ArithmeticStaysBetweenParents<sbyte>(sbyte.MinValue, sbyte.MaxValue);
        ArithmeticStaysBetweenParents<short>(short.MinValue, short.MaxValue);
        ArithmeticStaysBetweenParents<ushort>(0, ushort.MaxValue);
        ArithmeticStaysBetweenParents<int>(int.MinValue, int.MaxValue);
        ArithmeticStaysBetweenParents<uint>(0, uint.MaxValue);
    }

    private static void SbxSpreadMatchesScalar<T>() where T : unmanaged, IBinaryFloatingPointIeee754<T>
    {
        // Parents -1 and 1: the child is beta, and SBX has P(|beta| <= 1) = 1/2 and P(beta > 0) = 1/2.
        var rng = new Rng(3);
        const int n = 100_003;
        T[] a = new T[n], b = new T[n], child = new T[n];
        a.AsSpan().Fill(-T.One);
        b.AsSpan().Fill(T.One);
        T bound = T.CreateChecked(100);
        RealOperators.Sbx<T>(a, b, child, -bound, bound, T.CreateChecked(15), ref rng);
        Assert.InRange(child.Count(c => T.Abs(c) <= T.One) / (double)n, 0.49, 0.51);
        Assert.InRange(child.Count(T.IsPositive) / (double)n, 0.49, 0.51);
        // E|beta| = ((e+1)/(e+2) + (e+1)/e) / 2 for eta = e.
        Assert.InRange(child.Average(c => double.CreateChecked(T.Abs(c))), 0.999, 1.009);
    }

    [Fact]
    public void Vectorized_sbx_has_the_sbx_distribution()
    {
        SbxSpreadMatchesScalar<float>();
        SbxSpreadMatchesScalar<double>();
    }

    [Theory]
    [InlineData(0.2f)]
    [InlineData(0.5f)]
    [InlineData(0.7f)]
    public void Wide_bit_flip_and_binomial_keep_the_rate_and_the_range(float rate)
    {
        var rng = new Rng(4);
        const int offset = 13, count = 64 * 1000 + 5;
        ulong[] bits = new ulong[1002], zeros = new ulong[1002], ones = new ulong[1002], trial = new ulong[1002];
        ones.AsSpan().Fill(~0UL);
        BitOperators.Flip(bits, offset, count, new GeometricSkip(rate), ref rng);
        BitOperators.Binomial(zeros, ones, trial, offset, count, rate, -1, ref rng);
        foreach (var words in new[] { bits, trial })
        {
            Assert.InRange(words.Sum(BitOperations.PopCount) / (double)count, rate - 0.01, rate + 0.01);
            Assert.Equal(0UL, words[0] & ((1UL << offset) - 1));
            Assert.Equal(0UL, words[^1]);
        }
    }

    [Fact]
    public void Wide_bit_operators_throw_on_a_short_span()
    {
        var rng = new Rng(5);
        var bits = new ulong[4];
        Assert.Throws<IndexOutOfRangeException>(() => BitOperators.Randomize(bits, 0, 64 * 16, ref rng));
        Assert.Throws<IndexOutOfRangeException>(() => BitOperators.Flip(bits, 0, 64 * 16, new GeometricSkip(0.5f), ref rng));
    }
}
