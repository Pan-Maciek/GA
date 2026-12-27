using System.Numerics;

namespace GA.Tests;

[Genome]
public readonly ref partial struct PreciseGenome
{
    [Gene, Domain(0, 1)]
    public partial ref double X { get; }
}

/// <summary>Differences far below float resolution at this magnitude (float ULP at 1000 is ~6e-5).</summary>
[Problem]
public sealed partial class PreciseProblem
{
    [Fitness]
    public double Score(PreciseGenome g) => 1000.0 + g.X * 1e-6;
}

public class GeometricSkipRegressionTests
{
    [Theory]
    [InlineData(1e-20f)]
    [InlineData(float.Epsilon)]
    [InlineData(5.55e-17f)]
    [InlineData(1e-10f)]
    [InlineData(0.3f)]
    [InlineData(0.999999f)]
    public void Never_returns_a_negative_skip(float rate)
    {
        var skip = new GeometricSkip(rate);
        var rng = new Rng(1);
        for (int i = 0; i < 20_000; i++)
            Assert.InRange(skip.Next(ref rng), 0, GeometricSkip.Never);
    }

    [Fact]
    public void Tiny_rates_never_select()
    {
        var rng = new Rng(2);
        foreach (float rate in new[] { 1e-20f, float.Epsilon })
        {
            var skip = new GeometricSkip(rate);
            for (int i = 0; i < 1000; i++) Assert.Equal(GeometricSkip.Never, skip.Next(ref rng));
        }
    }

    [Fact]
    public void Mean_skip_matches_the_geometric_distribution()
    {
        var skip = new GeometricSkip(0.1f);
        Assert.Equal(0.1f, skip.Rate);
        var rng = new Rng(3);
        double sum = 0;
        const int n = 200_000;
        for (int i = 0; i < n; i++) sum += skip.Next(ref rng);
        Assert.InRange(sum / n, 8.8, 9.2); // (1 - p) / p = 9
    }

    [Fact]
    public void Precomputed_skip_overloads_match_rate_overloads_exactly()
    {
        foreach (float rate in new[] { 0f, 0.01f, 0.25f, 1f })
        {
            var skip = new GeometricSkip(rate);

            float[] f1 = new float[32], f2 = new float[32];
            var r1 = new Rng(77); var r2 = new Rng(77);
            RealOperators.Gaussian<float>(f1, -1f, 1f, 0.1f, rate, ref r1);
            RealOperators.Gaussian<float>(f2, -1f, 1f, 0.1f, skip, ref r2);
            Assert.Equal(f1, f2);

            int[] i1 = new int[32], i2 = new int[32];
            r1 = new Rng(88); r2 = new Rng(88);
            IntegerOperators.Creep<int>(i1, -10, 10, 2, rate, ref r1);
            IntegerOperators.Creep<int>(i2, -10, 10, 2, skip, ref r2);
            Assert.Equal(i1, i2);

            ulong[] b1 = [~0UL, ~0UL], b2 = [~0UL, ~0UL];
            r1 = new Rng(99); r2 = new Rng(99);
            BitOperators.Flip(b1, 5, 90, rate, ref r1);
            BitOperators.Flip(b2, 5, 90, skip, ref r2);
            Assert.Equal(b1, b2);
        }
    }

    [Fact]
    public void Mutation_operators_survive_tiny_rates_on_long_spans()
    {
        var rng = new Rng(4);
        var reals = new float[1000];
        var ints = new int[1000];
        var bits = new ulong[16];
        foreach (float rate in new[] { 1e-20f, float.Epsilon })
        {
            RealOperators.Gaussian<float>(reals, -1, 1, 0.1f, rate, ref rng);
            RealOperators.RandomReset<float>(reals, -1, 1, rate, ref rng);
            IntegerOperators.RandomReset<int>(ints, -5, 5, rate, ref rng);
            IntegerOperators.Creep<int>(ints, -5, 5, 1, rate, ref rng);
            BitOperators.Flip(bits, 0, 1000, rate, ref rng);
        }
        Assert.All(reals, x => Assert.Equal(0f, x));
        Assert.All(ints, x => Assert.Equal(0, x));
        Assert.All(bits, x => Assert.Equal(0UL, x));
    }
}

public class ShortSpanMutationTests
{
    [Fact]
    public void Short_spans_respect_rate_extremes()
    {
        var rng = new Rng(5);
        var bits = new ulong[1];
        BitOperators.Flip(bits, 3, 5, 1f, ref rng);
        Assert.Equal(0b11111000UL, bits[0]);
        BitOperators.Flip(bits, 3, 5, 0f, ref rng);
        Assert.Equal(0b11111000UL, bits[0]);

        float[] genes = [0.5f, 0.5f, 0.5f];
        RealOperators.Gaussian<float>(genes, 0, 1, 0.1f, 0f, ref rng);
        Assert.All(genes, x => Assert.Equal(0.5f, x));
    }

    [Fact]
    public void Short_span_bernoulli_matches_the_rate()
    {
        var rng = new Rng(6);
        int flipped = 0;
        const int trials = 100_000;
        for (int t = 0; t < trials; t++)
        {
            var bits = new ulong[1];
            BitOperators.Flip(bits, 0, 1, 0.25f, ref rng);
            flipped += (int)bits[0];
        }
        Assert.InRange(flipped / (double)trials, 0.24, 0.26);
    }

    [Fact]
    public void Short_spans_are_deterministic_per_seed()
    {
        int[] Run()
        {
            var rng = new Rng(7);
            int[] g = [0, 0, 0];
            for (int i = 0; i < 100; i++) IntegerOperators.Creep<int>(g, -50, 50, 2, 0.3f, ref rng);
            return g;
        }
        Assert.Equal(Run(), Run());
    }
}

public class RealDomainTests
{
    public static TheoryData<float, float> FloatDomains => new()
    {
        { -0.1f, 0.2f }, { -3e38f, 3e38f }, { -float.MaxValue, float.MaxValue }, { 1f, 1f }, { 0f, float.Epsilon },
    };

    public static TheoryData<double, double> DoubleDomains => new()
    {
        { -0.1, 0.2 }, { -1.7e308, 1.7e308 }, { -double.MaxValue, double.MaxValue }, { 2.0, 2.0 },
    };

    [Theory]
    [MemberData(nameof(FloatDomains))]
    public void Float_operators_stay_in_domain(float min, float max) => AssertOperatorsStayInDomain(min, max);

    [Theory]
    [MemberData(nameof(DoubleDomains))]
    public void Double_operators_stay_in_domain(double min, double max) => AssertOperatorsStayInDomain(min, max);

    private static void AssertOperatorsStayInDomain<T>(T min, T max)
        where T : unmanaged, IBinaryFloatingPointIeee754<T>
    {
        var rng = new Rng(8);
        const int n = 64;
        var a = new T[n];
        var b = new T[n];
        var child = new T[n];
        void Check(T[] values, string op)
        {
            foreach (var v in values)
                Assert.True(T.IsFinite(v) && v >= min && v <= max, $"{op}: {v} outside [{min}, {max}]");
        }

        for (int trial = 0; trial < 200; trial++)
        {
            RealOperators.RandomUniform<T>(a, min, max, ref rng);
            Check(a, "RandomUniform");
            RealOperators.RandomUniform<T>(b, min, max, ref rng);
            if (trial % 4 == 0) { a.AsSpan().Fill(max); b.AsSpan().Fill(trial % 8 == 0 ? max : min); }

            RealOperators.Blend<T>(a, b, child, min, max, T.CreateTruncating(0.5), ref rng);
            Check(child, "Blend");
            RealOperators.Sbx<T>(a, b, child, min, max, T.CreateTruncating(2.0), ref rng);
            Check(child, "Sbx");
            RealOperators.Arithmetic<T>(a, b, child, ref rng);
            Check(child, "Arithmetic");

            RealOperators.Gaussian<T>(child, min, max, T.CreateTruncating(10.0), 1f, ref rng);
            Check(child, "Gaussian");
            RealOperators.Gaussian<T>(child.AsSpan(0, 3), min, max, T.CreateTruncating(0.1), 1f, ref rng);
            Check(child, "Gaussian (short)");
            RealOperators.RandomReset<T>(child, min, max, 1f, ref rng);
            Check(child, "RandomReset");
            RealOperators.RandomReset<T>(child.AsSpan(0, 2), min, max, 1f, ref rng);
            Check(child, "RandomReset (short)");
        }
    }

    [Fact]
    public void EncodeReal_with_empty_domain_is_well_defined()
    {
        var bits = new ulong[1];
        BitCodec.EncodeReal(bits, 0, 16, 1.5f, 1.5f, true, 1.5f);
        Assert.Equal(0UL, bits[0]);
        Assert.Equal(1.5f, BitCodec.DecodeReal<float>(bits, 0, 16, 1.5f, 1.5f, true));

        BitCodec.EncodeReal(bits, 0, 16, 0.0, 1.0, false, double.NaN);
        Assert.Equal(0UL, bits[0]);
    }

    [Fact]
    public void Sbx_short_circuits_equal_genes_and_clamps_to_domain()
    {
        double[] a = [0.25, 10.0, -10.0, 0.5];
        double[] b = [0.25, 10.0, -10.0, -0.5];
        var child = new double[4];

        var rng = new Rng(123);
        var expectedRng = rng;
        expectedRng.NextUInt64(); // only element 3 differs, so only one draw should be consumed

        RealOperators.Sbx<double>(a, b, child, -1.0, 1.0, 15.0, ref rng);

        Assert.Equal(0.25, child[0]);
        Assert.Equal(1.0, child[1]);   // clamped from 10.0
        Assert.Equal(-1.0, child[2]);  // clamped from -10.0
        Assert.InRange(child[3], -1.0, 1.0);
        Assert.Equal(expectedRng.NextUInt64(), rng.NextUInt64());
    }

    [Fact]
    public void Binary_reals_handle_the_widest_domains()
    {
        var bits = new ulong[1];
        foreach (float v in new[] { -3e38f, 0f, 1e37f, 3e38f })
        {
            BitCodec.EncodeReal(bits, 0, 20, -3e38f, 3e38f, true, v);
            float decoded = BitCodec.DecodeReal<float>(bits, 0, 20, -3e38f, 3e38f, true);
            Assert.True(float.IsFinite(decoded));
            Assert.Equal(v, decoded, 6e32f); // resolution (6e38 / (2^20 - 1))
        }

        BitCodec.EncodeReal(bits, 0, 52, -double.MaxValue, double.MaxValue, false, double.MaxValue);
        Assert.Equal(double.MaxValue, BitCodec.DecodeReal<double>(bits, 0, 52, -double.MaxValue, double.MaxValue, false));
        BitCodec.EncodeReal(bits, 0, 52, -double.MaxValue, double.MaxValue, false, -double.MaxValue);
        Assert.Equal(-double.MaxValue, BitCodec.DecodeReal<double>(bits, 0, 52, -double.MaxValue, double.MaxValue, false));
    }

    [Fact]
    public void Binary_integers_handle_the_full_long_range()
    {
        var bits = new ulong[1];
        BitCodec.EncodeInteger(bits, 0, 64, long.MinValue, long.MaxValue, false, long.MaxValue);
        Assert.Equal(long.MaxValue, BitCodec.DecodeInteger(bits, 0, 64, long.MinValue, long.MaxValue, false));
        BitCodec.EncodeInteger(bits, 0, 64, long.MinValue, long.MaxValue, false, long.MinValue);
        Assert.Equal(long.MinValue, BitCodec.DecodeInteger(bits, 0, 64, long.MinValue, long.MaxValue, false));
        Assert.Equal(5, BitCodec.DecodeInteger(bits, 0, 8, 5, 5, true));
    }
}

public class IntegerOperatorTests
{
    [Fact]
    public void Ulong_extremes() => AssertStaysInDomain<ulong>(ulong.MaxValue - 5, ulong.MaxValue);

    [Fact]
    public void Ulong_full_range() => AssertStaysInDomain<ulong>(0, ulong.MaxValue);

    [Fact]
    public void Long_near_max() => AssertStaysInDomain<long>(long.MaxValue - 3, long.MaxValue);

    [Fact]
    public void Long_full_range() => AssertStaysInDomain<long>(long.MinValue, long.MaxValue);

    [Fact]
    public void Small_and_128_bit_types()
    {
        AssertStaysInDomain<byte>(250, 255);
        AssertStaysInDomain<sbyte>(sbyte.MinValue, sbyte.MaxValue);
        AssertStaysInDomain<int>(-3, 3);
        AssertStaysInDomain<Int128>(Int128.MinValue, Int128.MaxValue);
        AssertStaysInDomain<UInt128>(UInt128.MaxValue - 10, UInt128.MaxValue);
        AssertStaysInDomain<Int128>(-(Int128)ulong.MaxValue * 4, (Int128)ulong.MaxValue * 4);
    }

    [Fact]
    public void Every_value_of_a_small_domain_is_reachable()
    {
        var rng = new Rng(9);
        var genes = new ulong[400];
        IntegerOperators.RandomUniform<ulong>(genes, ulong.MaxValue - 3, ulong.MaxValue, ref rng);
        Assert.Equal(4, genes.Distinct().Count());

        var degenerate = new ulong[4];
        IntegerOperators.RandomUniform<ulong>(degenerate, ulong.MaxValue, ulong.MaxValue, ref rng);
        Assert.All(degenerate, v => Assert.Equal(ulong.MaxValue, v));
    }

    [Fact]
    public void Creep_clamps_at_the_type_limits()
    {
        var rng = new Rng(10);
        long[] genes = [long.MaxValue, long.MinValue, long.MaxValue, long.MinValue, 0, 0, 0, 0, 0];
        for (int i = 0; i < 50; i++)
        {
            IntegerOperators.Creep<long>(genes, long.MinValue, long.MaxValue, 5, 1f, ref rng);
            // A wrap-around would move a gene to the opposite end of the range.
            Assert.All(new[] { genes[0], genes[2] }, g => Assert.True(g >= long.MaxValue - 250, $"{g}"));
            Assert.All(new[] { genes[1], genes[3] }, g => Assert.True(g <= long.MinValue + 250, $"{g}"));
        }
        ulong[] top = [ulong.MaxValue];
        for (int i = 0; i < 100; i++)
        {
            IntegerOperators.Creep<ulong>(top, ulong.MaxValue - 2, ulong.MaxValue, 5, 1f, ref rng);
            Assert.InRange(top[0], ulong.MaxValue - 2, ulong.MaxValue);
        }
    }

    [Fact]
    public void Arithmetic_stays_between_the_parents()
    {
        var rng = new Rng(11);
        ulong[] a = [ulong.MaxValue, ulong.MaxValue - 1000, 0, ulong.MaxValue];
        ulong[] b = [ulong.MaxValue, ulong.MaxValue - 1, ulong.MaxValue, 0];
        var child = new ulong[4];
        for (int t = 0; t < 500; t++)
        {
            IntegerOperators.Arithmetic<ulong>(a, b, child, ref rng);
            for (int i = 0; i < a.Length; i++)
                Assert.InRange(child[i], Math.Min(a[i], b[i]), Math.Max(a[i], b[i]));
        }
        long[] la = [long.MaxValue, long.MinValue], lb = [long.MaxValue - 7, long.MaxValue];
        var lc = new long[2];
        for (int t = 0; t < 500; t++)
        {
            IntegerOperators.Arithmetic<long>(la, lb, lc, ref rng);
            for (int i = 0; i < la.Length; i++)
                Assert.InRange(lc[i], Math.Min(la[i], lb[i]), Math.Max(la[i], lb[i]));
        }
    }

    private static void AssertStaysInDomain<T>(T min, T max)
        where T : unmanaged, IBinaryInteger<T>
    {
        var rng = new Rng(12);
        var a = new T[16];
        var b = new T[16];
        var c = new T[16];
        for (int trial = 0; trial < 300; trial++)
        {
            IntegerOperators.RandomUniform<T>(a, min, max, ref rng);
            IntegerOperators.RandomUniform<T>(b, min, max, ref rng);
            Check(a); Check(b);
            IntegerOperators.Arithmetic<T>(a, b, c, ref rng);
            Check(c);
            IntegerOperators.Creep<T>(c, min, max, 3, 1f, ref rng);
            Check(c);
            IntegerOperators.RandomReset<T>(c, min, max, 1f, ref rng);
            Check(c);
            IntegerOperators.RandomReset<T>(c.AsSpan(0, 2), min, max, 1f, ref rng);
            Check(c);
        }

        void Check(T[] values)
        {
            foreach (var v in values)
                Assert.True(v >= min && v <= max, $"{v} outside [{min}, {max}]");
        }
    }
}

public class AliasSafeCrossoverTests
{
    private delegate void SpanCrossover(ReadOnlySpan<int> a, ReadOnlySpan<int> b, Span<int> child, ref Rng rng);
    private delegate void BitCrossover(ReadOnlySpan<ulong> a, ReadOnlySpan<ulong> b, Span<ulong> child, int offset, int count, ref Rng rng);

    public static TheoryData<string> Names => ["Uniform", "SinglePoint", "TwoPoint"];

    private static SpanCrossover Span(string name) => name switch
    {
        "Uniform" => CrossoverOperators.Uniform,
        "SinglePoint" => CrossoverOperators.SinglePoint,
        _ => CrossoverOperators.TwoPoint,
    };

    private static BitCrossover Bits(string name) => name switch
    {
        "Uniform" => BitOperators.Uniform,
        "SinglePoint" => BitOperators.SinglePoint,
        _ => BitOperators.TwoPoint,
    };

    [Theory]
    [MemberData(nameof(Names))]
    public void Span_crossover_with_child_aliasing_a_parent(string name)
    {
        var op = Span(name);
        for (ulong seed = 0; seed < 200; seed++)
        {
            int[] a = Enumerable.Range(0, 20).ToArray();
            int[] b = Enumerable.Range(100, 20).ToArray();
            var expected = new int[20];
            var rng = new Rng(seed);
            op(a, b, expected, ref rng);

            int[] aliasA = (int[])a.Clone();
            rng = new Rng(seed);
            op(aliasA, b, aliasA, ref rng);
            Assert.Equal(expected, aliasA);

            int[] aliasB = (int[])b.Clone();
            rng = new Rng(seed);
            op(a, aliasB, aliasB, ref rng);
            Assert.Equal(expected, aliasB);
        }
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void Bit_crossover_with_child_aliasing_a_parent(string name)
    {
        var op = Bits(name);
        var src = new Rng(13);
        for (ulong seed = 0; seed < 300; seed++)
        {
            int offset = src.NextInt(100), count = 1 + src.NextInt(190 - offset);
            ulong[] a = [src.NextUInt64(), src.NextUInt64(), src.NextUInt64()];
            ulong[] b = [src.NextUInt64(), src.NextUInt64(), src.NextUInt64()];
            ulong[] expected = [src.NextUInt64(), src.NextUInt64(), src.NextUInt64()];
            var rng = new Rng(seed);
            op(a, b, expected, offset, count, ref rng);

            ulong[] aliasA = (ulong[])a.Clone();
            rng = new Rng(seed);
            op(aliasA, b, aliasA, offset, count, ref rng);
            Assert.Equal(Outside(a, offset, count, expected), aliasA);

            ulong[] aliasB = (ulong[])b.Clone();
            rng = new Rng(seed);
            op(a, aliasB, aliasB, offset, count, ref rng);
            Assert.Equal(Outside(b, offset, count, expected), aliasB);
        }
    }

    [Fact]
    public void Bit_two_point_takes_exactly_the_middle_section_from_b()
    {
        var src = new Rng(14);
        for (ulong seed = 0; seed < 300; seed++)
        {
            int offset = src.NextInt(100), count = 1 + src.NextInt(190 - offset);
            ulong[] a = [src.NextUInt64(), src.NextUInt64(), src.NextUInt64()];
            ulong[] b = [~a[0], ~a[1], ~a[2]];
            var child = new ulong[3];
            var rng = new Rng(seed);
            var copy = rng;
            int p = copy.NextInt(count + 1), q = copy.NextInt(count + 1);
            if (p > q) (p, q) = (q, p);
            BitOperators.TwoPoint(a, b, child, offset, count, ref rng);
            for (int i = 0; i < count; i++)
            {
                int bit = offset + i;
                ulong[] from = i >= p && i < q ? b : a;
                Assert.Equal((from[bit >> 6] >> (bit & 63)) & 1, (child[bit >> 6] >> (bit & 63)) & 1);
            }
        }
    }

    /// <summary><paramref name="inside"/> within [offset, offset+count), <paramref name="outside"/> elsewhere.</summary>
    private static ulong[] Outside(ulong[] outside, int offset, int count, ulong[] inside)
    {
        var r = new ulong[outside.Length];
        for (int w = 0; w < r.Length; w++)
        {
            ulong m = 0;
            for (int bit = 0; bit < 64; bit++)
                if (w * 64 + bit >= offset && w * 64 + bit < offset + count) m |= 1UL << bit;
            r[w] = (outside[w] & ~m) | (inside[w] & m);
        }
        return r;
    }
}

public class EngineValidationTests
{
    private static readonly GaOptions Valid = new() { PopulationSize = 10, Seed = 1 };

    [Fact]
    public void Constructors_reject_null_arguments()
    {
        IProblem<Sphere> problem = new SumProblem();
        Assert.Throws<ArgumentNullException>("problem", () => new GeneticAlgorithm<Sphere>(null!, o => o));
        Assert.Throws<ArgumentNullException>("configure", () => new GeneticAlgorithm<Sphere>(problem, (Func<GaOptions, GaOptions>)null!));
        Assert.Throws<ArgumentNullException>("configure", () => GeneticAlgorithm.Create<Sphere>((Func<GaOptions, GaOptions>)null!));
        Assert.Throws<ArgumentException>("configure", () => new GeneticAlgorithm<Sphere>(problem, _ => null!));
        Assert.Throws<ArgumentNullException>("problem", () => new GeneticAlgorithm<Sphere>(null!, Valid));
    }

    [Theory]
    [InlineData(float.NaN)]
    [InlineData(-0.1f)]
    [InlineData(1.5f)]
    [InlineData(float.PositiveInfinity)]
    public void Rates_must_be_probabilities(float rate)
    {
        Assert.Throws<ArgumentOutOfRangeException>("value", () => GeneticAlgorithm.Create<Sphere>(Valid with { MutationRate = Rate.Fixed(rate) }));
        Assert.Throws<ArgumentOutOfRangeException>("CrossoverRate", () => GeneticAlgorithm.Create<Sphere>(Valid with { CrossoverRate = rate }));
    }

    [Fact]
    public void Boundary_rates_are_accepted()
    {
        GeneticAlgorithm.Create<Sphere>(Valid with { MutationRate = Rate.Fixed(0f), CrossoverRate = 1f });
        GeneticAlgorithm.Create<Sphere>(Valid with { MutationRate = Rate.Fixed(1f), CrossoverRate = 0f });
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Max_degree_of_parallelism_must_be_positive(int degree)
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            nameof(GaOptions.MaxDegreeOfParallelism),
            () => GeneticAlgorithm.Create<Sphere>(Valid with { MaxDegreeOfParallelism = degree }));
    }

    [Fact]
    public void Adaptive_chunking_and_degree_of_parallelism_stay_deterministic()
    {
        var serial = new GeneticAlgorithm<MixedGenome>(new SumProblem(), new GaOptions { PopulationSize = 250, Seed = 19, Parallel = false });
        serial.Run(25);
        var expected = serial.Scores.ToArray();

        foreach (int degree in new[] { 1, 2, 4, 6, 12 })
        {
            var parallel = new GeneticAlgorithm<MixedGenome>(new SumProblem(), new GaOptions
            {
                PopulationSize = 250,
                Seed = 19,
                Parallel = true,
                MaxDegreeOfParallelism = degree,
            });
            parallel.Run(25);
            Assert.Equal(expected, parallel.Scores.ToArray());
        }
    }

    [Fact]
    public void Elite_must_leave_room_for_children()
    {
        Assert.Throws<ArgumentOutOfRangeException>("EliteCount", () => GeneticAlgorithm.Create<Sphere>(Valid with { EliteCount = 10 }));
        Assert.Throws<ArgumentOutOfRangeException>("EliteCount", () => GeneticAlgorithm.Create<Sphere>(Valid with { EliteCount = 11 }));
        Assert.Throws<ArgumentOutOfRangeException>("EliteCount", () => GeneticAlgorithm.Create<Sphere>(new GaOptions { PopulationSize = 1 }));
        GeneticAlgorithm.Create<Sphere>(Valid with { EliteCount = 9 }).Step();
    }

    [Fact]
    public void Run_validates_its_arguments()
    {
        var ga = GeneticAlgorithm.Create<Sphere>(Valid);
        Assert.Throws<ArgumentOutOfRangeException>("generations", () => ga.Run(-1));
        Assert.Throws<ArgumentOutOfRangeException>("maxGenerations", () => ga.Run(-1, _ => false));
        Assert.Throws<ArgumentNullException>("stop", () => ga.Run(5, null!));
        Assert.Throws<ArgumentNullException>("stop", () => ga.Run((Func<GeneticAlgorithm<Sphere>, bool>)null!));
        ga.Run(0);
        Assert.Equal(0, ga.Generation);
    }
}

public class DoubleFitnessTests
{
    [Fact]
    public void Double_fitness_keeps_full_precision()
    {
        var storage = PopulationStorage.For<PreciseGenome>(2);
        storage.View<PreciseGenome>(0).X = 0;
        storage.View<PreciseGenome>(1).X = 1;
        var scores = new double[2];
        ((IProblem<PreciseGenome>)new PreciseProblem()).Evaluate(storage, scores, 0, 2);
        Assert.Equal(1000.0, scores[0]);
        Assert.Equal(1000.0 + 1e-6, scores[1]);
        Assert.True(scores[1] > scores[0]);
    }

    [Fact]
    public void Engine_reports_double_fitness_and_selects_on_it()
    {
        var ga = new GeneticAlgorithm<PreciseGenome>(new PreciseProblem(), new GaOptions { PopulationSize = 50, Seed = 3, Parallel = false });
        ga.Run(30);
        Assert.True(ga.BestFitness > 1000.0, $"{ga.BestFitness:R}");
        Assert.Equal(1000.0 + ga.Best.X * 1e-6, ga.BestFitness);
        Assert.Equal(ga.Scores[ga.BestIndex], ga.GetFitness(ga.BestIndex));
    }
}

[CollectionDefinition("AllocationRegression", DisableParallelization = true)]
public sealed class AllocationRegressionCollection;

[Collection("AllocationRegression")]
public class AllocationRegressionTests
{
    /// <summary>
    /// A serial generation must not allocate. ForRange once captured its parameters in the Parallel.For lambda,
    /// which made the compiler allocate the closure at method entry even on the serial path (32 B per step).
    /// </summary>
    [Fact]
    public void Serial_step_does_not_allocate()
    {
        var ga = GeneticAlgorithm.Create<Sphere>(o => o with { Seed = 1, PopulationSize = 200, Parallel = false });
        ga.Run(50); // JIT and tier up first

        long before = GC.GetAllocatedBytesForCurrentThread();
        ga.Run(500);
        long perStep = (GC.GetAllocatedBytesForCurrentThread() - before) / 500;

        Assert.Equal(0, perStep);
    }

    [Theory]
    [MemberData(nameof(SelectionTests.All), MemberType = typeof(SelectionTests))]
    public void Selection_step_does_not_allocate(Selection selection)
    {
        var ga = GeneticAlgorithm.Create<Sphere>(o => o with { Seed = 1, PopulationSize = 500, Parallel = false, Selection = selection });
        ga.Run(50);

        long before = GC.GetAllocatedBytesForCurrentThread();
        ga.Run(300);
        Assert.Equal(0, (GC.GetAllocatedBytesForCurrentThread() - before) / 300);
    }

    [Fact]
    public void Best_tracking_and_the_duration_check_do_not_allocate()
    {
        // Elite 0 and random parents keep the best changing for a while; Elapsed must not allocate either.
        var ga = GeneticAlgorithm.Create<Sphere>(o => o with
        {
            Seed = 2, PopulationSize = 100, Parallel = false, EliteCount = 0, Selection = Selection.Tournament(1), MaxDuration = TimeSpan.FromDays(1),
        });
        ga.Run(50);

        long before = GC.GetAllocatedBytesForCurrentThread();
        ga.Run(300);
        _ = ga.Elapsed;
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [Fact]
    public void Parallel_step_does_not_allocate()
    {
        var ga = GeneticAlgorithm.Create<Sphere>(o => o with { Seed = 1, PopulationSize = 1024, Parallel = true });
        ga.Run(80); // Warm up ThreadPool queues and tiered JIT across worker threads

        // The process-wide total includes the test host: a heartbeat (~1 B/step) and, once per process, up to about 140 KB within
        // the first second after the parallel tests, even when this test only sleeps. An allocation of the engine is in every
        // window, so the cleanest one counts. Parallel.For used >1 KB/step.
        long threadPerStep = long.MaxValue, totalPerStep = long.MaxValue;
        for (int window = 0; window < 8 && (threadPerStep > 0 || totalPerStep > 16); window++)
        {
            long threadBefore = GC.GetAllocatedBytesForCurrentThread();
            long totalBefore = GC.GetTotalAllocatedBytes(precise: true);
            ga.Run(400);
            threadPerStep = Math.Min(threadPerStep, (GC.GetAllocatedBytesForCurrentThread() - threadBefore) / 400);
            totalPerStep = Math.Min(totalPerStep, (GC.GetTotalAllocatedBytes(precise: true) - totalBefore) / 400);
        }

        Assert.Equal(0, threadPerStep);
        Assert.InRange(totalPerStep, 0, 16);
    }

    [Fact]
    public void Parallel_step_propagates_problem_exceptions_cleanly()
    {
        var problem = new ThrowingProblem();
        var ga = new GeneticAlgorithm<Sphere>(problem, new GaOptions { PopulationSize = 512, Seed = 2, Parallel = true });
        problem.Fail = true;
        var ex = Assert.Throws<EvaluationException>(() => ga.Step());
        Assert.IsType<InvalidOperationException>(ex.InnerException);
        Assert.Equal("GeneticAlgorithm", ex.Engine);
        Assert.Equal("Evaluate", ex.Phase);
        Assert.Equal(1, ex.Generation);
        Assert.Equal(2UL, ex.Seed);
        Assert.True(ex.IndividualIndex >= 128);

        // Runner remains reusable once the failure condition is cleared.
        problem.Fail = false;
        ga.Step();
        Assert.Equal(1, ga.Generation);
    }

    private sealed class ThrowingProblem : IProblem<Sphere>
    {
        public volatile bool Fail;
        public Goal Goal => Goal.Minimize;
        public void Evaluate(PopulationStorage population, Span<double> scores, int start, int end)
        {
            if (Fail && start >= 128) throw new InvalidOperationException("boom");
            scores[start..end].Clear();
        }
    }
}
