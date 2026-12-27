namespace GA.Tests;

[Genome]
public readonly ref partial struct TwoRuntimeSpans
{
    [Gene(Length = Gene.Runtime), Domain(-1, 1)]
    public partial Span<float> A { get; }

    [Gene(Length = Gene.Runtime), Domain(-1, 1)]
    public partial Span<float> B { get; }
}

public readonly record struct TwoFieldItem(
    [Domain(0, 100)] int Count,
    [Domain(-10, 10)] float Weight);

[Genome]
public readonly ref partial struct MixedStructSpanDeGenome
{
    [Gene(Length = 10)]
    public partial Span<TwoFieldItem> Items { get; }
}

[Genome]
public readonly ref partial struct BoolOnlyGenome
{
    [Gene] public partial bool A { get; set; }
    [Gene] public partial bool B { get; set; }
}

public class ReviewBugFixTests
{
    private sealed class Tradeoff2DProblem : IMultiObjectiveProblem<ZdtGenome>
    {
        private static readonly Goal[] _goals = [Goal.Maximize, Goal.Maximize];
        public int ObjectiveCount => 2;
        public ReadOnlySpan<Goal> Goals => _goals;

        public void Evaluate(PopulationStorage population, Span<double> scores, int start, int end)
        {
            for (int i = start; i < end; i++)
            {
                double x = population.View<ZdtGenome>(i).X[0];
                scores[i * 2] = x;
                scores[i * 2 + 1] = 1.0 - x;
            }
        }
    }

    private sealed class NaNMultiObjProblem(int objectives) : IMultiObjectiveProblem<ZdtGenome>
    {
        private readonly Goal[] _goals = Enumerable.Repeat(Goal.Maximize, objectives).ToArray();
        public int ObjectiveCount => objectives;
        public ReadOnlySpan<Goal> Goals => _goals;

        public void Evaluate(PopulationStorage population, Span<double> scores, int start, int end)
        {
            for (int i = start; i < end; i++)
            {
                var x = population.View<ZdtGenome>(i).X;
                for (int o = 0; o < objectives; o++)
                    scores[i * objectives + o] = i % 5 == 0 && o == 0 ? double.NaN : x[o];
            }
        }
    }

    private sealed class NaNFirstSingleObjProblem : IProblem<Sphere>
    {
        public Goal Goal => Goal.Maximize;
        public void Evaluate(PopulationStorage population, Span<double> scores, int start, int end)
        {
            for (int i = start; i < end; i++)
                scores[i] = i == 0 ? double.NaN : 1.0 + i;
        }
    }

    private sealed class WideDescriptorQdProblem : IQualityDiversityProblem<Sphere>
    {
        private static readonly DescriptorAxis[] _axes = [new("x", -1e308, 1e308, 10)];
        public Goal Goal => Goal.Maximize;
        public int DescriptorCount => 1;
        public ReadOnlySpan<DescriptorAxis> Descriptors => _axes;

        public void Evaluate(PopulationStorage population, Span<double> scores, int start, int end)
        {
            for (int i = start; i < end; i++) scores[i] = i == 0 ? double.NaN : 5.0;
        }

        public void Evaluate(PopulationStorage population, Span<double> scores, Span<double> descriptors, Span<double> violations, int start, int end)
        {
            for (int i = start; i < end; i++)
            {
                scores[i] = i == 0 ? double.NaN : 5.0;
                descriptors[i] = 0.0;
            }
        }
    }

    private sealed class ThrowingProblem : IProblem<Sphere>
    {
        public bool ShouldThrow;
        public Goal Goal => Goal.Maximize;
        public void Evaluate(PopulationStorage population, Span<double> scores, int start, int end)
        {
            if (ShouldThrow) throw new InvalidOperationException("boom");
            for (int i = start; i < end; i++) scores[i] = population.View<Sphere>(i).X[0];
        }
    }

    [Fact]
    public void Nsga2_inject_preserves_extreme_pareto_endpoints_when_entire_population_is_rank_0()
    {
        var nsga = new Nsga2<ZdtGenome>(new Tradeoff2DProblem(), new Nsga2Options
        {
            PopulationSize = 10,
            Seed = 7,
            Parallel = false,
        });

        // Every point on (x, 1-x) is non-dominated -> ParetoFrontCount == PopulationSize.
        Assert.Equal(nsga.PopulationSize, nsga.ParetoFrontCount);
        double maxF0 = nsga.GetObjective(0, 0);
        double maxF1 = nsga.GetObjective(nsga.PopulationSize - 1, 1);

        // Inject a strictly dominated interior point; both extreme endpoints (crowding = +Inf) must survive.
        var scratch = PopulationStorage.For<ZdtGenome>(1);
        scratch.View<ZdtGenome>(0).X[0] = 0.5;
        nsga.Inject(scratch.View<ZdtGenome>(0), count: 1);

        bool hasMaxF0 = false, hasMaxF1 = false;
        for (int i = 0; i < nsga.PopulationSize; i++)
        {
            if (nsga.GetObjective(i, 0) == maxF0) hasMaxF0 = true;
            if (nsga.GetObjective(i, 1) == maxF1) hasMaxF1 = true;
        }
        Assert.True(hasMaxF0, "Extreme objective-0 endpoint should not be overwritten by Inject.");
        Assert.True(hasMaxF1, "Extreme objective-1 endpoint should not be overwritten by Inject.");
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void Nsga2_handles_NaN_objectives_without_throwing(int objectives)
    {
        var nsga = new Nsga2<ZdtGenome>(new NaNMultiObjProblem(objectives), new Nsga2Options
        {
            PopulationSize = 20,
            Seed = 11,
            Parallel = false,
        });
        nsga.Step();
        Assert.True(nsga.ParetoFrontCount >= 1);
        Assert.False(double.IsNaN(nsga.GetObjective(0, 0)));
    }

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void NonDominatedSorter_general_matches_naive_reference(int m)
    {
        var rng = new Rng(1234 + (ulong)m);
        const int n = 80;
        var scores = new double[n * m];
        var violations = new double[n];
        var sorter = new NonDominatedSorter(n, m);

        for (int trial = 0; trial < 20; trial++)
        {
            for (int i = 0; i < n; i++)
            {
                // Include duplicates and ties to stress edge cases.
                if (i > 0 && rng.NextInt(10) == 0)
                {
                    int src = rng.NextInt(i);
                    Array.Copy(scores, src * m, scores, i * m, m);
                }
                else
                {
                    for (int o = 0; o < m; o++)
                        scores[i * m + o] = rng.NextInt(6);
                }
            }

            // Reference O(M N^2) front ranks
            var expectedRank = new int[n];
            var domCount = new int[n];
            var domList = Enumerable.Range(0, n).Select(_ => new List<int>()).ToArray();
            for (int a = 0; a < n; a++)
            {
                for (int b = a + 1; b < n; b++)
                {
                    bool aBetter = false, bBetter = false;
                    for (int o = 0; o < m; o++)
                    {
                        double sa = scores[a * m + o], sb = scores[b * m + o];
                        if (sa > sb) aBetter = true;
                        else if (sb > sa) bBetter = true;
                    }
                    if (aBetter && !bBetter) { domList[a].Add(b); domCount[b]++; }
                    else if (bBetter && !aBetter) { domList[b].Add(a); domCount[a]++; }
                }
            }
            var current = Enumerable.Range(0, n).Where(i => domCount[i] == 0).ToList();
            int rank = 0;
            while (current.Count > 0)
            {
                var next = new List<int>();
                foreach (int p in current)
                {
                    expectedRank[p] = rank;
                    foreach (int q in domList[p])
                        if (--domCount[q] == 0) next.Add(q);
                }
                current = next;
                rank++;
            }

            int fronts = sorter.Sort(scores, violations, n, n, constrained: false, out int feasible);
            Assert.Equal(n, feasible);
            Assert.Equal(rank, fronts);
            for (int f = 0; f < fronts; f++)
            {
                var front = sorter.GetFront(f);
                foreach (int id in front)
                    Assert.Equal(f, expectedRank[id]);
            }
        }
    }

    [Fact]
    public void Engines_ignore_NaN_at_index_0_for_best_and_elites()
    {
        var problem = new NaNFirstSingleObjProblem();
        var ga = new GeneticAlgorithm<Sphere>(problem, new GaOptions { PopulationSize = 16, EliteCount = 3, Seed = 1, Parallel = false });
        Assert.Equal(15, ga.BestIndex);
        Assert.Equal(16.0, ga.BestFitness);
        ga.Step();
        Assert.False(double.IsNaN(ga.BestFitness));

        var de = new DifferentialEvolution<Sphere>(problem, new DeOptions { PopulationSize = 16, Seed = 1, Parallel = false });
        Assert.Equal(15, de.BestIndex);
        Assert.Equal(16.0, de.BestFitness);
    }

    [Fact]
    public void RealOperators_DifferentialTrial_avoids_midpoint_overflow_and_is_alias_safe()
    {
        // Float domain where (max - min) * 4 is finite, but max + x > float.MaxValue.
        float fMin = 3.0e38f, fMax = 3.2e38f;
        var target = Enumerable.Repeat(3.1e38f, 16).ToArray();
        var donor = Enumerable.Repeat(3.2e38f, 16).ToArray();
        var diffA = Enumerable.Repeat(3.2e38f, 16).ToArray();
        var diffB = Enumerable.Repeat(3.0e38f, 16).ToArray();
        var trial = new float[16];
        var rng = new Rng(1);

        RealOperators.DifferentialTrial<float>(target, donor, diffA, diffB, trial, fMin, fMax, 1.0f, 1.0f, currentToBase: false, forcedIndex: 0, ref rng);
        // v = 3.2e38 + 0.2e38 = 3.4e38 > 3.2e38 -> midpoint of (3.2e38, 3.1e38) = 3.15e38 (NOT clamped to 3.2e38!).
        for (int i = 0; i < trial.Length; i++)
            Assert.InRange(trial[i], 3.14e38f, 3.16e38f);

        // Aliasing test: trial aliases target when forcedIndex lies inside the SIMD prefix.
        double[] t1 = [1, 2, 3, 4, 5, 6, 7, 8];
        double[] t2 = (double[])t1.Clone();
        double[] b = [9, 9, 9, 9, 9, 9, 9, 9];
        double[] a = [8, 8, 8, 8, 8, 8, 8, 8];
        double[] c = [0, 0, 0, 0, 0, 0, 0, 0];
        var outSeparate = new double[8];
        var r1 = new Rng(42);
        var r2 = new Rng(42);
        RealOperators.DifferentialTrial<double>(t1, b, a, c, outSeparate, -100, 100, 0.5f, 0.0f, currentToBase: true, forcedIndex: 2, ref r1);
        RealOperators.DifferentialTrial<double>(t2, b, a, c, t2, -100, 100, 0.5f, 0.0f, currentToBase: true, forcedIndex: 2, ref r2);
        Assert.Equal(outSeparate, t2);
    }

    [Fact]
    public void BitCodec_EncodeReal_64_bits_at_max_roundtrips()
    {
        Span<ulong> bits = stackalloc ulong[1];
        BitCodec.EncodeReal(bits, 0, 64, 0.0, 10.0, gray: false, 10.0);
        Assert.Equal(ulong.MaxValue, bits[0]);
        Assert.Equal(10.0, BitCodec.DecodeReal(bits, 0, 64, 0.0, 10.0, gray: false));
    }

    [Fact]
    public void MapElites_LocateCell_handles_wide_finite_bounds_and_NaN_scores()
    {
        var qd = new MapElites<Sphere>(new WideDescriptorQdProblem(), new MapElitesOptions
        {
            BatchSize = 8,
            InitialPopulationSize = 8,
            Seed = 3,
            Parallel = false,
        });
        Assert.Equal(5, qd.LocateCell([0.0]));
        Assert.Equal(7, qd.LocateCell([5e307]));
        Assert.Equal(0, qd.LocateCell([-1e308]));
        Assert.Equal(9, qd.LocateCell([1e308]));
        Assert.Equal(5.0, qd.BestFitness);
    }

    [Fact]
    public void DifferentialEvolution_replace_is_exception_safe()
    {
        var problem = new ThrowingProblem();
        var de = new DifferentialEvolution<Sphere>(problem, new DeOptions { PopulationSize = 8, Seed = 5, Parallel = false });
        double original = de[0].X[0];
        double originalFitness = de.GetFitness(0);

        var replacement = PopulationStorage.For<Sphere>(1);
        replacement.View<Sphere>(0).X[0] = 4.25f;
        problem.ShouldThrow = true;
        var ex = Assert.Throws<EvaluationException>(() => de.Replace(0, replacement.View<Sphere>(0)));
        Assert.IsType<InvalidOperationException>(ex.InnerException);
        Assert.Equal("DifferentialEvolution", ex.Engine);
        Assert.Equal("Evaluate", ex.Phase);
        Assert.Equal(0, ex.IndividualIndex);
        Assert.Equal(5UL, ex.Seed);

        Assert.Equal(original, de[0].X[0]);
        Assert.Equal(originalFitness, de.GetFitness(0));
    }

    [Fact]
    public void RuntimeSized_CopyTo_rejects_different_shape_with_same_record_size()
    {
        var shape1 = new TwoRuntimeSpans.Shape(aLength: 10, bLength: 20);
        var shape2 = new TwoRuntimeSpans.Shape(aLength: 20, bLength: 10);
        Assert.Equal(shape1.RecordSize, shape2.RecordSize);

        var s1 = PopulationStorage.For<TwoRuntimeSpans>(1, shape1);
        var s2 = PopulationStorage.For<TwoRuntimeSpans>(1, shape2);
        Assert.Throws<ArgumentException>(() => s1.View<TwoRuntimeSpans>(0).CopyTo(s2.View<TwoRuntimeSpans>(0)));
    }

    [Fact]
    public void DifferentialRecombine_forces_only_one_coordinate_across_struct_span_when_cr_is_zero()
    {
        var store = PopulationStorage.For<MixedStructSpanDeGenome>(5);
        for (int s = 0; s < 4; s++)
        {
            var items = store.View<MixedStructSpanDeGenome>(s).Items;
            for (int i = 0; i < items.Length; i++)
                items[i] = new TwoFieldItem(10 + s * 10 + i, s * 2.0f + i * 0.1f);
        }

        var rng = new Rng(99);
        MixedStructSpanDeGenome.DifferentialRecombine(
            store.View<MixedStructSpanDeGenome>(0),
            store.View<MixedStructSpanDeGenome>(1),
            store.View<MixedStructSpanDeGenome>(2),
            store.View<MixedStructSpanDeGenome>(3),
            store.View<MixedStructSpanDeGenome>(4),
            scaleFactor: 0.8f, crossoverRate: 0.0f, currentToBase: true, ref rng);

        var target = store.View<MixedStructSpanDeGenome>(0).Items;
        var trial = store.View<MixedStructSpanDeGenome>(4).Items;
        int changedFields = 0;
        for (int i = 0; i < target.Length; i++)
        {
            if (trial[i].Count != target[i].Count) changedFields++;
            if (trial[i].Weight != target[i].Weight) changedFields++;
        }
        Assert.Equal(1, changedFields);
    }

    [Fact]
    public void BoolOnlyGenome_setter_works_without_other_genes()
    {
        var store = PopulationStorage.For<BoolOnlyGenome>(1);
        var g = store.View<BoolOnlyGenome>(0);
        g.A = true;
        g.B = false;
        Assert.True(g.A);
        Assert.False(g.B);
        g.B = true;
        g.A = false;
        Assert.False(g.A);
        Assert.True(g.B);
    }

    [Fact]
    public void BitOperators_Flip_rate_one_flips_exact_range()
    {
        ulong[] bits = [0xAAAA_AAAA_AAAA_AAAAUL, 0x5555_5555_5555_5555UL, 0xF0F0_F0F0_F0F0_F0F0UL];
        ulong[] expected = (ulong[])bits.Clone();
        int offset = 13, count = 130;
        for (int p = offset; p < offset + count; p++)
            expected[p >> 6] ^= 1UL << (p & 63);

        var rng = new Rng(7);
        BitOperators.Flip(bits, offset, count, new GeometricSkip(1f), ref rng);
        Assert.Equal(expected, bits);
    }
}
