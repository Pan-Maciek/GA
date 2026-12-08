using System.Numerics;
using System.Runtime.InteropServices;
using GA.Generators;
using Microsoft.CodeAnalysis.Diagnostics;

namespace GA.Tests;

[Genome]
public readonly ref partial struct LargeStructSpanGenome
{
    [Gene(Length = 32)] public partial Span<Layer> Layers { get; }

    [Fitness]
    public float Score()
    {
        float total = 0;
        foreach (var l in Layers)
            total += l.Units + (l.Bias ? 5f : 0f) - l.Dropout;
        return total;
    }
}

/// <summary>One gene of every kind that is mutated unit by unit: a span of these is mutated with one skip (MutateSpan).</summary>
[Genome]
public readonly ref partial struct UnitChild
{
    [Gene, Domain(-1000, 1000)] public partial ref float X { get; }
    [Gene(Length = 2), Domain(0, 1_000_000)] public partial Span<int> N { get; }
    [Gene] public partial bool B { get; set; }
    [Gene(Length = 3)] public partial BitSet Bits { get; }
    [Gene] public partial Direction D { get; set; }
    [Gene(Length = 2)] public partial Span<Direction> Ds { get; }
}

[Genome]
public readonly ref partial struct UnitParent
{
    [Gene(Length = 60)] public partial GenomeSpan<UnitChild> Kids { get; }
    [Gene, Domain(0, 1)] public partial ref float Own { get; }
}

public class FastPathTests
{
    [Fact]
    public void Genome_span_children_are_mutated_with_one_skip_over_all_their_units()
    {
        var storage = PopulationStorage.For<UnitParent>(1);
        var g = storage.View<UnitParent>(0);
        var rng = new Rng(6);
        UnitParent.Randomize(g, ref rng);
        // Per unit kind: changed units, and units looked at.
        var changed = new int[6];
        int rounds = 2000, kids = g.Kids.Length;
        for (int r = 0; r < rounds; r++)
        {
            var before = new (float X, int N0, int N1, bool B, bool[] Bits, Direction D, Direction[] Ds)[kids];
            for (int k = 0; k < kids; k++)
            {
                var c = g.Kids[k];
                before[k] = (c.X, c.N[0], c.N[1], c.B, [c.Bits[0], c.Bits[1], c.Bits[2]], c.D, c.Ds.ToArray());
            }
            UnitParent.Mutate(g, 0.05f, ref rng);
            for (int k = 0; k < kids; k++)
            {
                var c = g.Kids[k];
                var b = before[k];
                if (c.X != b.X) changed[0]++;
                if (c.N[0] != b.N0) changed[1]++;
                if (c.N[1] != b.N1) changed[1]++;
                if (c.B != b.B) changed[2]++;
                for (int i = 0; i < 3; i++) if (c.Bits[i] != b.Bits[i]) changed[3]++;
                if (c.D != b.D) changed[4]++;
                for (int i = 0; i < 2; i++) if (c.Ds[i] != b.Ds[i]) changed[5]++;
            }
        }
        int[] units = [1, 2, 1, 3, 1, 2];
        for (int kind = 0; kind < 6; kind++)
            Assert.InRange(changed[kind] / (double)(units[kind] * kids * rounds), 0.046, 0.054);
    }

    [Fact]
    public void Genome_span_mutation_agrees_between_the_rate_and_skip_overloads()
    {
        var store = PopulationStorage.For<UnitParent>(2);
        var init = new Rng(9);
        UnitParent.Randomize(store.View<UnitParent>(0), ref init);
        store.CopyTo(0, store, 1);
        foreach (float rate in new[] { 0f, 0.01f, 0.25f, 1f })
        {
            var r1 = new Rng(44);
            var r2 = new Rng(44);
            UnitParent.Mutate(store.View<UnitParent>(0), rate, ref r1);
            UnitParent.Mutate(store.View<UnitParent>(1), new GeometricSkip(rate), ref r2);
            Assert.Equal(store.RecordBytes(0).ToArray(), store.RecordBytes(1).ToArray());
            Assert.Equal(r1.NextUInt64(), r2.NextUInt64());
        }
    }

    [Fact]
    public void Only_children_mutated_unit_by_unit_get_a_span_mutation()
    {
        var result = GeneratorTests.Run("""
            [Genome] public readonly ref partial struct Plain { [Gene(Length = 4), Domain(0, 1)] public partial Span<float> V { get; } }
            [Genome] public readonly ref partial struct Scaled { [Gene(Length = 4, MutationRateFactor = 2), Domain(0, 1)] public partial Span<float> V { get; } }
            [Genome] public readonly ref partial struct Shuffled { [Gene(Length = 4), Domain(0, 1), SwapMutation] public partial Span<float> V { get; } }
            [Genome]
            public readonly ref partial struct Parent
            {
                [Gene(Length = 5)] public partial GenomeSpan<Plain> A { get; }
                [Gene(Length = 5)] public partial GenomeSpan<Scaled> B { get; }
                [Gene(Length = 5)] public partial GenomeSpan<Shuffled> C { get; }
                [Gene(Length = 1)] public partial GenomeSpan<Plain> D { get; }
            }
            """);
        Assert.Empty(result.GeneratorDiagnostics);
        Assert.Empty(result.CompilationErrors);
        string Source(string name) => result.Sources.Single(s => s.Contains($"partial struct {name}"));
        Assert.Contains("MutateSpan(", Source("Plain"));
        Assert.DoesNotContain("MutateSpan(", Source("Scaled"));
        Assert.DoesNotContain("MutateSpan(", Source("Shuffled"));
        string parent = Source("Parent");
        Assert.Contains("global::Plain.MutateSpan(ref", parent);
        Assert.Single(parent.Split('\n'), line => line.Contains("MutateSpan(ref"));
    }

    [Fact]
    public void Ziggurat_gaussian_matches_standard_normal_moments_and_reaches_tails()
    {
        var rng = new Rng(42);
        const int n = 250_000;
        double sum = 0, sumSq = 0, sumQuad = 0;
        int beyondTail = 0;
        for (int i = 0; i < n; i++)
        {
            double z = rng.NextGaussian();
            sum += z;
            double z2 = z * z;
            sumSq += z2;
            sumQuad += z2 * z2;
            if (Math.Abs(z) > 3.45) beyondTail++;
        }

        double mean = sum / n;
        double variance = sumSq / n - mean * mean;
        double kurtosis = (sumQuad / n) / (variance * variance);

        Assert.InRange(mean, -0.015, 0.015);
        Assert.InRange(variance, 0.98, 1.02);
        Assert.InRange(kurtosis, 2.90, 3.10);
        Assert.True(beyondTail > 50, $"Expected tail samples beyond R=3.44, saw {beyondTail}");
    }

    [Fact]
    public void Uniform_crossover_simd_matches_scalar_bit_selection_for_all_element_sizes()
    {
        CheckUniformSimd<byte>(137);
        CheckUniformSimd<ushort>(137);
        CheckUniformSimd<uint>(137);
        CheckUniformSimd<ulong>(137);
        CheckUniformSimd<Vec3>(45); // 24-byte struct fallback

        static void CheckUniformSimd<T>(int length) where T : unmanaged
        {
            var a = new T[length];
            var b = new T[length];
            var rawRng = new Rng(99);
            Span<byte> bytesA = MemoryMarshal.AsBytes(a.AsSpan());
            Span<byte> bytesB = MemoryMarshal.AsBytes(b.AsSpan());
            for (int i = 0; i < bytesA.Length; i++)
            {
                bytesA[i] = (byte)(rawRng.NextUInt64() & 0xFF);
                bytesB[i] = (byte)(rawRng.NextUInt64() & 0xFF);
            }

            var expected = new T[length];
            var rScalar = new Rng(12345);
            int idx = 0;
            while (idx < length)
            {
                ulong mask = rScalar.NextUInt64();
                int end = Math.Min(length, idx + 64);
                for (; idx < end; idx++, mask >>= 1)
                    expected[idx] = (mask & 1) != 0 ? a[idx] : b[idx];
            }

            var actual = new T[length];
            var rSimd = new Rng(12345);
            CrossoverOperators.Uniform<T>(a, b, actual, ref rSimd);
            Assert.Equal(expected, actual);
            Assert.Equal(rScalar.NextUInt64(), rSimd.NextUInt64());

            // Alias safety: child == a and child == b
            var aliasA = (T[])a.Clone();
            rSimd = new Rng(12345);
            CrossoverOperators.Uniform<T>(aliasA, b, aliasA, ref rSimd);
            Assert.Equal(expected, aliasA);

            var aliasB = (T[])b.Clone();
            rSimd = new Rng(12345);
            CrossoverOperators.Uniform<T>(a, aliasB, aliasB, ref rSimd);
            Assert.Equal(expected, aliasB);
        }
    }

    [Fact]
    public void Wide_bit_operators_are_alias_safe_and_preserve_surrounding_bits()
    {
        var src = new Rng(77);
        for (ulong seed = 0; seed < 200; seed++)
        {
            int offset = src.NextInt(150);
            int count = 200 + src.NextInt(300); // spans 4..8 64-bit words
            ulong[] a = new ulong[10], b = new ulong[10], expected = new ulong[10];
            for (int w = 0; w < 10; w++)
            {
                a[w] = src.NextUInt64();
                b[w] = src.NextUInt64();
                expected[w] = src.NextUInt64();
            }

            foreach (int mode in new[] { 0, 1, 2 })
            {
                ulong[] refBuf = (ulong[])expected.Clone();
                var r1 = new Rng(seed);
                RunOp(mode, a, b, refBuf, offset, count, ref r1);

                ulong[] aliasA = (ulong[])a.Clone();
                var r2 = new Rng(seed);
                RunOp(mode, aliasA, b, aliasA, offset, count, ref r2);

                ulong[] aliasB = (ulong[])b.Clone();
                var r3 = new Rng(seed);
                RunOp(mode, a, aliasB, aliasB, offset, count, ref r3);

                for (int bit = 0; bit < 640; bit++)
                {
                    ulong expA = bit >= offset && bit < offset + count ? (refBuf[bit >> 6] >> (bit & 63)) & 1 : (a[bit >> 6] >> (bit & 63)) & 1;
                    ulong expB = bit >= offset && bit < offset + count ? (refBuf[bit >> 6] >> (bit & 63)) & 1 : (b[bit >> 6] >> (bit & 63)) & 1;
                    Assert.Equal(expA, (aliasA[bit >> 6] >> (bit & 63)) & 1);
                    Assert.Equal(expB, (aliasB[bit >> 6] >> (bit & 63)) & 1);
                }
            }
        }

        static void RunOp(int mode, ReadOnlySpan<ulong> a, ReadOnlySpan<ulong> b, Span<ulong> c, int off, int cnt, ref Rng r)
        {
            if (mode == 0) BitOperators.Uniform(a, b, c, off, cnt, ref r);
            else if (mode == 1) BitOperators.SinglePoint(a, b, c, off, cnt, ref r);
            else BitOperators.TwoPoint(a, b, c, off, cnt, ref r);
        }
    }

    [Fact]
    public void IndexOfMax_breaks_ties_to_first_index_and_ignores_nan()
    {
        var rng = new Rng(55);
        for (int len = 1; len <= 70; len++)
        {
            var scores = new double[len];
            for (int t = 0; t < 30; t++)
            {
                for (int i = 0; i < len; i++)
                {
                    int kind = rng.NextInt(10);
                    scores[i] = kind == 0 ? double.NaN : kind == 1 ? double.NegativeInfinity : rng.NextInt(5); // plenty of ties
                }
                int expected = 0;
                for (int i = 1; i < len; i++)
                    if (scores[i] > scores[expected]) expected = i;

                Assert.Equal(expected, GeneticAlgorithm<Sphere>.IndexOfMax(scores));
            }
        }
    }

    [Fact]
    public void RecordHash_handles_all_lengths_and_avalanches_single_bit_flips()
    {
        var rng = new Rng(88);
        foreach (int len in new[] { 0, 1, 3, 4, 7, 8, 15, 24, 31, 32, 33, 63, 64, 96, 257 })
        {
            var data = new byte[len];
            for (int i = 0; i < len; i++) data[i] = (byte)rng.NextInt(256);
            ulong h1 = RecordHash.Compute(data, 123);
            ulong h2 = RecordHash.Compute(data, 123);
            Assert.Equal(h1, h2);

            if (len > 0)
            {
                data[len / 2] ^= 1;
                ulong flipped = RecordHash.Compute(data, 123);
                Assert.NotEqual(h1, flipped);
                Assert.InRange(BitOperations.PopCount(h1 ^ flipped), 12, 52);
            }
        }
    }

    [Fact]
    public void Struct_span_uses_MutateSpan_and_rate_and_skip_overloads_agree()
    {
        var store = PopulationStorage.For<LargeStructSpanGenome>(2);
        var init = new Rng(9);
        LargeStructSpanGenome.Randomize(store.View<LargeStructSpanGenome>(0), ref init);
        store.CopyTo(0, store, 1);

        foreach (float rate in new[] { 0f, 0.01f, 0.25f, 1f })
        {
            var r1 = new Rng(44);
            var r2 = new Rng(44);
            LargeStructSpanGenome.Mutate(store.View<LargeStructSpanGenome>(0), rate, ref r1);
            LargeStructSpanGenome.Mutate(store.View<LargeStructSpanGenome>(1), new GeometricSkip(rate), ref r2);
            Assert.Equal(store.RecordBytes(0).ToArray(), store.RecordBytes(1).ToArray());
            Assert.Equal(r1.NextUInt64(), r2.NextUInt64());
        }

        var ga = GeneticAlgorithm.Create<LargeStructSpanGenome>(o => o with { Seed = 2, PopulationSize = 80 });
        ga.Run(40);
        Assert.True(ga.BestFitness > 1500f);
    }

    [Fact]
    public void Contiguous_bit_genes_coalesce_in_randomize_and_uniform_crossover()
    {
        var result = GeneratorTests.Run("""
            [Genome]
            public readonly ref partial struct Bits3
            {
                [Gene] public partial bool A { get; set; }
                [Binary(Bits = 10), Gene, Domain(0, 1)] public partial float B { get; set; }
                [Gene] public partial bool C { get; set; }
            }
            """);
        Assert.Empty(result.GeneratorDiagnostics);
        Assert.Empty(result.CompilationErrors);
        string src = result.Sources.Single();
        Assert.Contains("global::GA.BitOperators.Randomize(genome.__bits, 0, 12, ref rng);", src);
        Assert.Contains("global::GA.BitOperators.Uniform(a.__bits, b.__bits, child.__bits, 0, 12, ref rng);", src);
    }

    [Fact]
    public void Cached_geometric_skip_rebuilds_only_when_rate_changes()
    {
        GeometricSkip cache = default;
        var rng0 = new Rng(1);
        var s0 = GeometricSkip.Cached(ref cache, 0f);
        Assert.Equal(GeometricSkip.Never, s0.Next(ref rng0));

        var s1 = GeometricSkip.Cached(ref cache, 0.25f);
        Assert.Equal(0.25f, s1.Rate);

        var s2 = GeometricSkip.Cached(ref cache, 0.25f);
        Assert.Equal(s1, s2);

        var s3 = GeometricSkip.Cached(ref cache, 1f);
        var rng = new Rng(2);
        Assert.Equal(0, s3.Next(ref rng));
    }

    [Fact]
    public async Task ReadOnlySpanAnalyzer_ignores_unrelated_span_locals_across_methods()
    {
        const string source = """
            [Genome] public readonly ref partial struct G { [Gene(Length = 4), Domain(0, 1)] public partial Span<float> X { get; } }
            [Problem] public sealed partial class P
            {
                [Fitness] public float F(G g)
                {
                    Span<int> scratch = stackalloc int[4];
                    scratch[0] = 42;
                    return g.X[0] + scratch[0];
                }
                public static void Unrelated(Span<float> other) { other[0] = 99f; }
            }
            """;
        var compilation = GeneratorTests.Compile(source);
        var diagnostics = await compilation.WithAnalyzers([new ReadOnlySpanAnalyzer()]).GetAnalyzerDiagnosticsAsync();
        Assert.Equal(["GA051"], diagnostics.Select(d => d.Id));
    }
}
