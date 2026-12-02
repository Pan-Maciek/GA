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

    public static TheoryData<ISelectionFactory> Wheels => [Selection.RouletteWheel, Selection.StochasticUniversalSampling];

    public static TheoryData<ISelectionFactory> All =>
        [Selection.Tournament(), Selection.RouletteWheel, Selection.StochasticUniversalSampling, Selection.Truncation(), Selection.Elite, Selection.Rank(), Selection.Rank(1.5f)];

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

    private static GaOptions With(ISelectionFactory method, int elite = 0) => new() { Selection = method, EliteCount = elite };

    [Fact]
    public void Roulette_is_proportional_to_the_score_above_the_worst()
    {
        // Negative scores on purpose: weights 0, 1, 2, 3, 4.
        var counts = Count(With(Selection.RouletteWheel), [-10, -9, -8, -7, -6], runs: 20_000);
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
            var counts = Count(With(Selection.StochasticUniversalSampling), scores, firstSeed: run);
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
        AssertShares(Count(With(Selection.Rank(1.5f)), [1, 2, 3, 4], runs: 20_000), [0.125, 5.0 / 24, 7.0 / 24, 0.375]);
        // Pressure 1 is uniform.
        AssertShares(Count(With(Selection.Rank(1f)), [1, 2, 3, 4], runs: 20_000), [0.25, 0.25, 0.25, 0.25]);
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
        foreach (float pressure in new[] { 0.99f, 2.01f, -1f, float.NaN, float.PositiveInfinity })
            Assert.Throws<ArgumentOutOfRangeException>("pressure", () => Selection.Rank(pressure));
        Assert.Equal(2f, Selection.Rank().Pressure);
        Assert.Equal(Selection.Rank(1.2f), new RankSelection(1.2f));
    }

    [Fact]
    public void Elite_selects_only_from_the_elite()
    {
        var counts = Count(With(Selection.Elite, elite: 2), [5, 1, 9, 3, 8, 2], runs: 200);
        Assert.Equal(800, counts[2] + counts[4]);
        Assert.InRange(counts[2], 300, 500);
    }

    [Theory]
    [MemberData(nameof(Wheels))]
    public void Wheels_survive_degenerate_scores(ISelectionFactory method)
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
    public void Wheels_respect_feasibility(ISelectionFactory method)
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
    public void Every_method_optimises_and_is_deterministic_in_parallel(ISelectionFactory method)
    {
        static (double First, double Last, float[] Genes) Run(ISelectionFactory method, bool parallel)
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
        Assert.Throws<ArgumentOutOfRangeException>("EliteCount", () => GeneticAlgorithm.Create<Sphere>(valid with { Selection = Selection.Elite, EliteCount = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>("size", () => Selection.Tournament(0));
        foreach (float fraction in new[] { 0f, -1f, 1.1f, float.NaN })
            Assert.Throws<ArgumentOutOfRangeException>("fraction", () => Selection.Truncation(fraction));
    }

    /// <summary>Always the individual at a fixed index.</summary>
    private sealed record FixedSelection(int Index) : ISelectionFactory, ISelection
    {
        public ISelection CreateSelector(int populationSize, int eliteCount) => this;
        public int Select(in SelectionContext population, int child, int parent, ref Rng rng) => Index;
    }

    [Fact]
    public void Custom_selections_plug_in()
    {
        Assert.Equal([0, 0, 0, 4], Count(With(new FixedSelection(3)), [4, 3, 2, 1]));
        Assert.Throws<ArgumentOutOfRangeException>(() => Count(With(new FixedSelection(4)), [4, 3, 2, 1]));
    }

    /// <summary>Records the generation seen by Prepare and checks that Select sees the same one.</summary>
    private sealed class GenerationProbe : ISelectionFactory, ISelection
    {
        public List<int> Seen { get; } = [];
        public ISelection CreateSelector(int populationSize, int eliteCount) => this;
        public void Prepare(in SelectionContext population, ref Rng rng) => Seen.Add(population.Generation);

        public int Select(in SelectionContext population, int child, int parent, ref Rng rng)
        {
            Assert.Equal(Seen[^1], population.Generation);
            return 0;
        }
    }

    [Fact]
    public void Selectors_see_the_current_generation()
    {
        var probe = new GenerationProbe();
        GeneticAlgorithm.Create<Sphere>(new GaOptions { Selection = probe, PopulationSize = 50, Seed = 1 }).Run(3);
        Assert.Equal([0, 1, 2], probe.Seen);
    }

    [Fact]
    public void Engines_sharing_options_do_not_share_selection_state()
    {
        foreach (ISelectionFactory selection in All)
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
