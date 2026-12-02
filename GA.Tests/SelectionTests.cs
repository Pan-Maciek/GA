namespace GA.Tests;

/// <summary>
/// Scores and violations come from tables for the first generation. Genomes are tagged with their index, so with
/// mutation and crossover off, the next generation shows exactly which parents were selected.
/// </summary>
file sealed class TableProblem(double[] scores, double[]? violations = null) : IProblem<Sphere>
{
    public Goal Goal => Goal.Maximize;
    public bool HasConstraints => violations is not null;

    public void Repair(PopulationStorage population, int start, int end, ulong seed, ulong stream)
    {
        if (stream != ulong.MaxValue - 1) return; // only the initial population
        for (int i = start; i < end; i++) population.View<Sphere>(i).X[0] = i;
    }

    public void Evaluate(PopulationStorage population, Span<double> target, int start, int end)
    {
        for (int i = start; i < end; i++) target[i] = scores[(int)population.View<Sphere>(i).X[0]];
    }

    public void EvaluateConstraints(PopulationStorage population, Span<double> target, int start, int end)
    {
        for (int i = start; i < end; i++) target[i] = violations![(int)population.View<Sphere>(i).X[0]];
    }
}

public class SelectionTests
{
    private const double Inf = double.PositiveInfinity;

    public static TheoryData<Selection> Wheels => [Selection.Proportional(Sampling.Independent), Selection.Proportional()];

    public static TheoryData<Selection> All =>
    [
        Selection.Tournament(), Selection.Tournament(2.5), Selection.Tournament(2, replacement: false), Selection.Tournament(2.5, replacement: false),
        Selection.Proportional(), Selection.Proportional(Sampling.Independent), Selection.SigmaScaled(), Selection.Truncation(), Selection.Best(20),
        Selection.Rank(), Selection.Rank(1.5, Sampling.Independent),
    ];

    /// <summary>How often each individual was selected as first parent, over <paramref name="runs"/> single generations.</summary>
    private static int[] Count(GaOptions options, double[] scores, double[]? violations = null, int runs = 1, int firstSeed = 0)
    {
        var counts = new int[scores.Length];
        for (int run = 0; run < runs; run++)
        {
            var ga = new GeneticAlgorithm<Sphere>(new TableProblem(scores, violations), options with
            {
                PopulationSize = scores.Length, MutationRate = Rate.Fixed(0f), CrossoverRate = 0f, Seed = (ulong)(firstSeed + run), Parallel = false,
            });
            ga.Step();
            for (int i = options.EliteCount; i < scores.Length; i++) counts[(int)ga[i].X[0]]++;
        }
        return counts;
    }

    private static GaOptions With(Selection method, int elite = 0) => new() { Selection = method, EliteCount = elite };

    [Fact]
    public void Roulette_is_proportional_to_the_score_above_the_worst()
    {
        // Negative scores on purpose: weights 0, 1, 2, 3, 4.
        var counts = Count(With(Selection.Proportional(Sampling.Independent)), [-10, -9, -8, -7, -6], runs: 20_000);
        Assert.Equal(0, counts[0]);
        for (int i = 1; i < 5; i++) Assert.InRange(counts[i] / 100_000.0, i / 10.0 - 0.01, i / 10.0 + 0.01);
    }

    [Fact]
    public void Universal_sampling_gives_every_individual_its_rounded_expectation()
    {
        double[] scores = [.. Enumerable.Range(0, 100).Select(i => (double)(i * 37 % 100))];
        double total = scores.Sum();
        for (int run = 0; run < 20; run++)
        {
            var counts = Count(With(Selection.Proportional()), scores, firstSeed: run);
            for (int i = 0; i < 100; i++)
            {
                double expected = scores[i] / total * 100;
                Assert.InRange(counts[i], Math.Floor(expected - 1e-9), Math.Ceiling(expected + 1e-9));
            }
        }
    }

    [Theory]
    [InlineData(0.3f, 30)]
    [InlineData(0.1f, 10)]
    [InlineData(0.001f, 1)]
    [InlineData(1f, 100)]
    public void Truncation_selects_uniformly_from_exactly_the_best(float fraction, int expected)
    {
        double[] scores = [.. Enumerable.Range(0, 100).Select(i => (double)(i * 37 % 100))];
        var counts = Count(With(Selection.Truncation(fraction)), scores, runs: 200);
        for (int i = 0; i < 100; i++)
        {
            if (scores[i] >= 100 - expected) Assert.InRange(counts[i] * expected / 20_000.0, 0.6, 1.4);
            else Assert.Equal(0, counts[i]);
        }
    }

    [Fact]
    public void Truncation_handles_ties_and_constraints()
    {
        var ties = Count(With(Selection.Truncation()), new double[50], runs: 100);
        Assert.Equal(5000, ties.Sum());

        // The fittest are infeasible: the least violating half must win.
        var counts = Count(With(Selection.Truncation()), [1, 2, 90, 91], [0, 0, 1, 2], runs: 100);
        Assert.Equal(0, counts[2] + counts[3]);
        Assert.True(counts[0] > 0 && counts[1] > 0);
    }


    private static void AssertShares(int[] counts, double[] shares, double tolerance = 0.01)
    {
        double total = counts.Sum();
        for (int i = 0; i < counts.Length; i++) Assert.InRange(counts[i] / total, shares[i] - tolerance, shares[i] + tolerance);
    }

    [Fact]
    public void Rank_weights_go_linearly_from_the_worst_to_the_best()
    {
        // Pressure 2 over four ranks: weights 0, 2/3, 4/3, 2. Scale does not matter, only the order.
        var counts = Count(With(Selection.Rank()), [-1e9, 3, 1e9, 2], runs: 20_000);
        Assert.Equal(0, counts[0]);
        AssertShares(counts, [0, 1.0 / 3, 1.0 / 2, 1.0 / 6]);
        // Pressure 1.5: weights 0.5, 5/6, 7/6, 1.5.
        AssertShares(Count(With(Selection.Rank(1.5)), [1, 2, 3, 4], runs: 20_000), [0.125, 5.0 / 24, 7.0 / 24, 0.375]);
        // Pressure 1 is uniform.
        AssertShares(Count(With(Selection.Rank(1)), [1, 2, 3, 4], runs: 20_000), [0.25, 0.25, 0.25, 0.25]);
    }

    [Fact]
    public void Rank_ties_share_the_average_weight()
    {
        // Positions 1 and 2 tie: (2/3 + 4/3) / 2 = 1 each. The worst weighs 0, the best 2.
        var counts = Count(With(Selection.Rank()), [5, 5, 1, 9], runs: 20_000);
        Assert.Equal(0, counts[2]);
        AssertShares(counts, [0.25, 0.25, 0, 0.5]);
        AssertShares(Count(With(Selection.Rank()), [2, 2, 2, 2], runs: 10_000), [0.25, 0.25, 0.25, 0.25]);
    }

    [Fact]
    public void Rank_handles_infinite_scores_and_single_individuals()
    {
        var o = With(Selection.Rank());
        var counts = Count(o, [-Inf, 1, 2, 1], runs: 20_000); // -inf is the worst (0), the 1s tie at 1, the best weighs 2
        Assert.Equal(0, counts[0]);
        AssertShares(counts, [0, 0.25, 0.5, 0.25]);
        AssertShares(Count(o, [-Inf, -Inf, -Inf, -Inf], runs: 10_000), [0.25, 0.25, 0.25, 0.25]);
        AssertShares(Count(o, [-Inf, Inf, 1, 1], runs: 20_000), [0, 0.5, 0.25, 0.25]);
        Assert.Equal([5], Count(o, [3], runs: 5));
    }

    [Fact]
    public void Rank_respects_feasibility()
    {
        // The fittest are the most violating, so from the worst: idx 3, idx 2, idx 0, idx 1.
        var counts = Count(With(Selection.Rank()), [1, 2, 1000, 2000], [0, 0, 1, 4], runs: 20_000);
        Assert.Equal(0, counts[3]);
        AssertShares(counts, [1.0 / 3, 1.0 / 2, 1.0 / 6, 0]);
        // None feasible: the least violating is best. Equal violation: the score decides, the three losers tie.
        AssertShares(Count(With(Selection.Rank()), [9, 1, 5], [3, 1, 2], runs: 20_000), [0, 2.0 / 3, 1.0 / 3]);
        AssertShares(Count(With(Selection.Rank()), [1, 1, 2, 1], [5, 5, 5, 5], runs: 20_000), [1.0 / 6, 1.0 / 6, 0.5, 1.0 / 6]);
    }

    [Fact]
    public void Rank_rejects_pressure_outside_one_to_two()
    {
        foreach (double pressure in new[] { 0.99, 2.01, -1, double.NaN, Inf })
            Assert.Throws<ArgumentOutOfRangeException>("pressure", () => Selection.Rank(pressure));
        Assert.Equal(Selection.Rank(), Selection.Rank(2));
        Assert.NotEqual(Selection.Rank(1.2), Selection.Rank(1.3));
    }

    [Fact]
    public void Best_selects_only_the_best()
    {
        var counts = Count(With(Selection.Best(2)), [5, 1, 9, 3, 8, 2], runs: 200);
        Assert.Equal(1200, counts[2] + counts[4]);
        Assert.InRange(counts[2], 500, 700);
        Assert.Equal(6, Count(With(Selection.Best(1)), [5, 1, 9, 3, 8, 2])[2]);
        Assert.Equal(Selection.Truncation(1.0), Selection.Truncation(1)); // always a fraction
        Assert.Throws<ArgumentOutOfRangeException>("count", () => Count(With(Selection.Best(7)), [5, 1, 9, 3, 8, 2]));
    }

    /// <summary>Passes everything on to another selection and records the pairs. For sequential runs.</summary>
    private sealed record Recording(Selection Inner) : Selection
    {
        public List<Parents> Pairs { get; } = [];
        public override Selector CreateSelector(in SelectionSetup setup) => new Recorder(Inner.CreateSelector(in setup), Pairs);

        private sealed class Recorder(Selector inner, List<Parents> pairs) : Selector
        {
            public override void Prepare(in SelectionContext population, ref Rng rng) => inner.Prepare(in population, ref rng);

            public override Parents Select(in SelectionContext population, int child, ref Rng rng)
            {
                var parents = inner.Select(in population, child, ref rng);
                pairs.Add(parents);
                return parents;
            }
        }
    }

    private static List<Parents> Pairs(Selection method, double[] scores, double[]? violations = null, int runs = 1)
    {
        var recording = new Recording(method);
        Count(With(recording), scores, violations, runs);
        return recording.Pairs;
    }

    private static int[] CountAll(IEnumerable<int> selected, int n)
    {
        var counts = new int[n];
        foreach (int i in selected) counts[i]++;
        return counts;
    }

    [Theory]
    [MemberData(nameof(All))]
    public void Nobody_is_paired_with_itself(Selection method)
    {
        double[] scores = [.. Enumerable.Range(0, 30).Select(i => (double)(i * 7 % 30))];
        var pairs = Pairs(method, scores, runs: 300);
        Assert.Equal(9000, pairs.Count);
        Assert.DoesNotContain(pairs, p => p.First == p.Second);
        pairs = Pairs(method, scores, [.. scores.Select(s => s % 3)], runs: 300);
        Assert.DoesNotContain(pairs, p => p.First == p.Second);
    }

    [Fact]
    public void Pairs_survive_tiny_populations_and_dominating_individuals()
    {
        foreach (Selection method in new[] { Selection.Tournament(), Selection.Tournament(2.5, replacement: false), Selection.Rank(), Selection.Proportional(Sampling.Independent), Selection.Truncation() })
        {
            Assert.All(Pairs(method, [3], runs: 20), p => Assert.Equal(new Parents(0, 0), p));
            Assert.All(Pairs(method, [3, 4], runs: 50), p => Assert.True(p.First is 0 or 1 && p.Second is 0 or 1));
        }
        // Only one individual has any weight, so it can only meet itself.
        Assert.All(Pairs(Selection.Proportional(Sampling.Independent), [1, 1, 5, 1], runs: 50), p => Assert.Equal(new Parents(2, 2), p));
        Assert.All(Pairs(Selection.Proportional(), [1, 1, 5, 1], runs: 50), p => Assert.Equal(new Parents(2, 2), p));
    }

    [Fact]
    public void Independent_partners_follow_the_weights_of_the_others()
    {
        // Weights 0, 1, 2, 3. For first parent 3 the partner is 1 or 2, in the ratio 1 : 2; for first parent 1 it is 2 or 3, 2 : 3.
        var pairs = Pairs(Selection.Proportional(Sampling.Independent), [0, 1, 2, 3], runs: 20_000);
        AssertShares(CountAll(pairs.Where(p => p.First == 3).Select(p => p.Second), 4), [0, 1.0 / 3, 2.0 / 3, 0], 0.015);
        AssertShares(CountAll(pairs.Where(p => p.First == 1).Select(p => p.Second), 4), [0, 0, 0.4, 0.6], 0.02);
    }

    [Fact]
    public void Universal_partners_also_get_their_rounded_expectation()
    {
        double[] scores = [.. Enumerable.Range(0, 100).Select(i => (double)(i * 37 % 100))];
        double total = scores.Sum();
        var counts = CountAll(Pairs(Selection.Proportional(), scores).Select(p => p.Second), 100);
        for (int i = 0; i < 100; i++)
            Assert.InRange(counts[i], Math.Floor(scores[i] / total * 100 - 1e-9), Math.Ceiling(scores[i] / total * 100 + 1e-9));
    }

    [Fact]
    public void Tournament_follows_its_size_and_excludes_the_first_parent_fairly()
    {
        double[] scores = [1, 2, 3, 4];
        double[] two = [1.0 / 16, 3.0 / 16, 5.0 / 16, 7.0 / 16], three = [1.0 / 64, 7.0 / 64, 19.0 / 64, 37.0 / 64];
        AssertShares(Count(With(Selection.Tournament(2)), scores, runs: 20_000), two);
        AssertShares(Count(With(Selection.Tournament(3)), scores, runs: 20_000), three);
        AssertShares(Count(With(Selection.Tournament(2.5)), scores, runs: 20_000), [.. two.Zip(three, (a, b) => (a + b) / 2)]);
        // Partner of 3: a tournament among 0, 1 and 2.
        var partners = Pairs(Selection.Tournament(2), scores, runs: 20_000).Where(p => p.First == 3).Select(p => p.Second);
        AssertShares(CountAll(partners, 4), [1.0 / 9, 3.0 / 9, 5.0 / 9, 0], 0.015);
        // The same with constraints: the scores are reversed, the violations decide.
        AssertShares(Count(With(Selection.Tournament(2)), [4, 3, 2, 1], [3, 2, 1, 0], runs: 20_000), two);
    }

    [Fact]
    public void Tournament_without_replacement_lets_everyone_compete_equally_often()
    {
        // 100 children, two parents each, size 2: four decks, so the best wins exactly 4 times and the worst never.
        double[] scores = [.. Enumerable.Range(0, 100).Select(i => (double)(i * 37 % 100))];
        int best = Array.IndexOf(scores, 99), worst = Array.IndexOf(scores, 0);
        for (int run = 0; run < 20; run++)
        {
            var counts = CountAll(Pairs(Selection.Tournament(2, replacement: false), scores, runs: run + 1).TakeLast(100).SelectMany(p => new[] { p.First, p.Second }), 100);
            Assert.Equal(4, counts[best]);
            Assert.Equal(0, counts[worst]);
            Assert.All(counts, c => Assert.InRange(c, 0, 4));
        }
    }

    [Fact]
    public void Sigma_scaling_tames_a_good_outlier()
    {
        // Weight 1 + z / 2: scores 1..5 have mean 3 and standard deviation sqrt(2).
        double[] expected = [.. new[] { -2.0, -1, 0, 1, 2 }.Select(d => (1 + d / Math.Sqrt(2) / 2) / 5)];
        AssertShares(Count(With(Selection.SigmaScaled(sampling: Sampling.Independent)), [1, 2, 3, 4, 5], runs: 20_000), expected);

        double[] scores = [.. Enumerable.Range(0, 200).Select(i => i == 7 ? 1e6 : i / 200.0)];
        Assert.InRange(Count(With(Selection.SigmaScaled()), scores)[7], 2, 10);
        Assert.True(Count(With(Selection.Proportional()), scores)[7] > 190);
        Assert.All(Count(With(Selection.SigmaScaled()), [3, 3, 3, 3], runs: 100), c => Assert.Equal(100, c));
    }

    private static Selection Weighted(IWeighting weighting, Sampling sampling = Sampling.Universal) => new WeightedSelection(weighting, sampling);

    private sealed record TableWeights(params double[] Values) : IWeighting
    {
        public void Fill(in SelectionContext population, Span<double> weights)
        {
            foreach (double w in weights) Assert.Equal(0, w);
            Values.CopyTo(weights);
        }
    }

    [Fact]
    public void Weights_are_sanitised_and_sampled()
    {
        AssertShares(Count(With(Weighted(new TableWeights(1, 0, 3, 4), Sampling.Independent)), [9, 9, 9, 9], runs: 20_000), [0.125, 0, 0.375, 0.5]);
        Assert.Equal([0, 100, 0, 300], Count(With(Weighted(new TableWeights(-5, 1, double.NaN, 3))), [9, 9, 9, 9], runs: 100));
        Assert.Equal([100, 100, 100, 100], Count(With(Weighted(new TableWeights(0, 0, 0, 0))), [1, 2, 3, 4], runs: 100));
        Assert.Throws<InvalidOperationException>(() => Count(With(Weighted(new TableWeights(1, Inf, 1, 1))), [1, 2, 3, 4]));
        Assert.Throws<ArgumentNullException>("weighting", () => Weighted(null!));
        Assert.Throws<ArgumentOutOfRangeException>("sampling", () => Selection.Rank(2, (Sampling)7));
    }

    private sealed record RankingProbe(List<int[]> Seen) : IWeighting
    {
        public void Fill(in SelectionContext population, Span<double> weights)
        {
            var order = population.WorstToBest;
            for (int i = 1; i < order.Length; i++) Assert.False(population.IsBetter(order[i - 1], order[i]));
            Seen.Add(order.ToArray());
        }
    }

    [Fact]
    public void Ranking_is_sorted_by_feasibility_and_recomputed_every_generation()
    {
        var probe = new RankingProbe([]);
        Count(With(Weighted(probe)), [5, 9, 7, 1, 2, 3], [0, 4, Inf, 0, 4, 0]);
        Assert.Equal([2, 4, 1, 3, 5, 0], probe.Seen[0]);

        probe.Seen.Clear();
        GeneticAlgorithm.Create<Sphere>(new GaOptions { Selection = Weighted(probe), PopulationSize = 50, Seed = 1 }).Run(5);
        Assert.Equal(5, probe.Seen.Count);
        Assert.NotEqual(probe.Seen[0], probe.Seen[1]);
    }

    [Theory]
    [MemberData(nameof(Wheels))]
    public void Wheels_survive_degenerate_scores(Selection method)
    {
        var o = With(method);
        Assert.All(Count(o, [3, 3, 3, 3], runs: 400), c => Assert.InRange(c, 300, 500));             // all equal
        Assert.All(Count(o, [-Inf, -Inf, -Inf, -Inf], runs: 400), c => Assert.InRange(c, 300, 500)); // all broken
        Assert.Equal([0, 0, 400, 0], Count(o, [-Inf, 1, 2, 1], runs: 100));
        Assert.Equal([0, 400, 0, 0], Count(o, [1, Inf, 2, -Inf], runs: 100));
        Assert.Equal([0, 300, 0], Count(o, [-double.MaxValue, double.MaxValue, -double.MaxValue], runs: 100));
    }

    [Theory]
    [MemberData(nameof(Wheels))]
    public void Wheels_respect_feasibility(Selection method)
    {
        var o = With(method);
        // f = 0.5; weights: 0.5 + 0, 0.5 + 1, 0.5 * 0.75, 0 (worst violation).
        var counts = Count(o, [1, 2, 1000, 2000], [0, 0, 1, 4], runs: 10_000);
        double[] weights = [0.5, 1.5, 0.375, 0];
        for (int i = 0; i < 4; i++) Assert.InRange(counts[i] / 40_000.0, weights[i] / 2.375 - 0.015, weights[i] / 2.375 + 0.015);

        Assert.Equal([400, 0, 0, 0], Count(o, [1, 9, 9, 9], [1, 2, 2, Inf], runs: 100));     // none feasible: least violating
        Assert.Equal([0, 0, 400, 0], Count(o, [1, 1, 2, 1], [5, 5, 5, 5], runs: 100));       // equal violation: score decides
        Assert.Equal([0, 0, 200, 200], [.. Count(o, [1, 1, 1, 1], [Inf, Inf, 3, 3], runs: 100).Select(c => c is > 130 and < 270 ? 200 : c)]);
    }

    [Theory]
    [MemberData(nameof(All))]
    public void Every_method_optimises_and_is_deterministic_in_parallel(Selection method)
    {
        static (double First, double Last, float[] Genes) Run(Selection method, bool parallel)
        {
            var ga = GeneticAlgorithm.Create<Sphere>(new GaOptions
            {
                Selection = method, PopulationSize = 400, EliteCount = 20, Seed = 11, Parallel = parallel, MaxDegreeOfParallelism = 4,
            });
            double first = ga.BestFitness;
            ga.Run(100);
            var genes = new List<float>();
            for (int i = 0; i < ga.PopulationSize; i++) genes.AddRange(ga[i].X.ToArray());
            return (first, ga.BestFitness, [.. genes]);
        }
        var sequential = Run(method, false);
        Assert.True(sequential.Last < sequential.First * 0.1, $"{sequential.First} -> {sequential.Last}");
        Assert.Equal(sequential.Genes, Run(method, true).Genes);
    }

    [Fact]
    public void Invalid_selection_options_are_rejected()
    {
        var valid = new GaOptions { PopulationSize = 10, Seed = 1 };
        Assert.Throws<ArgumentNullException>("Selection", () => GeneticAlgorithm.Create<Sphere>(valid with { Selection = null! }));
        foreach (double size in new[] { 0, 0.99, double.NaN, Inf })
            Assert.Throws<ArgumentOutOfRangeException>("size", () => Selection.Tournament(size));
        foreach (double deviations in new[] { 0, -1, double.NaN, Inf })
            Assert.Throws<ArgumentOutOfRangeException>("deviations", () => Selection.SigmaScaled(deviations));
        Assert.Throws<ArgumentOutOfRangeException>("count", () => Selection.Best(0));
        foreach (double fraction in new[] { 0, -1, 1.1, double.NaN })
            Assert.Throws<ArgumentOutOfRangeException>("fraction", () => Selection.Truncation(fraction));
    }

    /// <summary>Always the individual at a fixed index.</summary>
    private sealed record FixedSelection(int Index) : Selection
    {
        public override Selector CreateSelector(in SelectionSetup setup) => new Fixed(Index);

        private sealed class Fixed(int index) : Selector
        {
            public override Parents Select(in SelectionContext population, int child, ref Rng rng) => new(index, index);
        }
    }

    [Fact]
    public void Custom_selections_plug_in()
    {
        Assert.Equal([0, 0, 0, 4], Count(With(new FixedSelection(3)), [4, 3, 2, 1]));
        Assert.Throws<ArgumentOutOfRangeException>(() => Count(With(new FixedSelection(4)), [4, 3, 2, 1]));
    }

    /// <summary>Records the generation seen by Prepare and checks that Select sees the same one.</summary>
    private sealed record GenerationProbe(List<int> Seen) : Selection
    {
        public override Selector CreateSelector(in SelectionSetup setup) => new Probe(Seen);

        private sealed class Probe(List<int> seen) : Selector
        {
            public override void Prepare(in SelectionContext population, ref Rng rng) => seen.Add(population.Generation);

            public override Parents Select(in SelectionContext population, int child, ref Rng rng)
            {
                Assert.Equal(seen[^1], population.Generation);
                return new Parents(0, 1);
            }
        }
    }

    [Fact]
    public void Selectors_see_the_current_generation()
    {
        var probe = new GenerationProbe([]);
        GeneticAlgorithm.Create<Sphere>(new GaOptions { Selection = probe, PopulationSize = 50, Seed = 1 }).Run(3);
        Assert.Equal([0, 1, 2], probe.Seen);
    }

    private sealed record SetupProbe(List<SelectionSetup> Seen) : Selection
    {
        public override Selector CreateSelector(in SelectionSetup setup)
        {
            Seen.Add(setup);
            return Tournament().CreateSelector(in setup);
        }
    }

    [Fact]
    public void Selections_are_told_what_stays_fixed()
    {
        var probe = new SetupProbe([]);
        var options = new GaOptions { Selection = probe, PopulationSize = 4, EliteCount = 1, MaxGenerations = 70, Parallel = false };
        _ = new GeneticAlgorithm<Sphere>(new TableProblem([1, 2, 3, 4]), options);
        _ = new GeneticAlgorithm<Sphere>(new TableProblem([1, 2, 3, 4], [0, 0, 1, 1]), options);
        Assert.Equal([new SelectionSetup(4, 3, false, 70), new SelectionSetup(4, 3, true, 70)], probe.Seen);
    }

    [Fact]
    public void Engines_sharing_options_do_not_share_selection_state()
    {
        foreach (Selection selection in All)
        {
            var options = new GaOptions { Selection = selection, PopulationSize = 100, Seed = 3, EliteCount = 5 };
            var alone = GeneticAlgorithm.Create<Sphere>(options);
            alone.Run(20);
            var a = GeneticAlgorithm.Create<Sphere>(options);
            var b = GeneticAlgorithm.Create<Sphere>(options with { Seed = 4, PopulationSize = 60 });
            for (int i = 0; i < 20; i++) { a.Step(); b.Step(); }
            Assert.Equal(alone.Scores.ToArray(), a.Scores.ToArray());
        }
    }
}
