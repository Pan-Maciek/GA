namespace GA.Tests;

[Genome]
public readonly ref partial struct MixedMutations
{
    [Permutation, Gene(Length = 10), SwapMutation(Weight = 3), DisplacementMutation] public partial Span<int> Order { get; }
}

/// <summary>Position-based, alternating-position and edge recombination crossover; displacement, Or-opt and polynomial mutation.</summary>
public class NewerOperatorTests
{
    private delegate void Cross(ReadOnlySpan<int> a, ReadOnlySpan<int> b, Span<int> child, ref Rng rng);

    private static readonly Cross[] Crossovers =
        [PermutationOperators.PositionBasedCrossover, PermutationOperators.AlternatingPositionCrossover, PermutationOperators.EdgeRecombinationCrossover];

    private static int[] Shuffled(int n, ref Rng rng) { var a = new int[n]; PermutationOperators.Randomize(a, ref rng); return a; }

    [Fact]
    public void Equal_parents_give_the_parent_and_the_child_may_alias_one()
    {
        foreach (var cross in Crossovers)
            foreach (int n in new[] { 0, 1, 2, 3, 10, 300 })
                for (int t = 0; t < 20; t++)
                {
                    var rng = new Rng(1, (ulong)n, (ulong)t);
                    int[] a = Shuffled(n, ref rng), b = Shuffled(n, ref rng), child = new int[n];
                    cross(a, a, child, ref rng);
                    Assert.Equal(a, child);

                    Rng r1 = rng, r2 = rng, r3 = rng;
                    cross(a, b, child, ref r1);
                    var x = (int[])a.Clone(); cross(x, b, x, ref r2); Assert.Equal(child, x);
                    x = (int[])b.Clone(); cross(a, x, x, ref r3); Assert.Equal(child, x);
                }
    }

    [Fact]
    public void Position_based_crossover_keeps_about_half_of_a_and_orders_the_rest_as_in_b()
    {
        const int n = 100, trials = 200;
        int kept = 0;
        for (int t = 0; t < trials; t++)
        {
            var rng = new Rng(2, 0, (ulong)t);
            int[] a = Shuffled(n, ref rng), b = Shuffled(n, ref rng), child = new int[n];
            PermutationOperators.PositionBasedCrossover(a, b, child, ref rng);
            var moved = child.Where((v, i) => v != a[i]).ToArray();
            Assert.Equal(b.Where(moved.Contains), moved);
            kept += n - moved.Length;
        }
        Assert.InRange(kept / (double)(n * trials), 0.47, 0.54); // 1/2, and a few that B puts in the same place
    }

    [Fact]
    public void Alternating_position_crossover_matches_the_textbook_example()
    {
        int[] a = [0, 1, 2, 3, 4, 5, 6, 7], b = [2, 6, 4, 0, 5, 7, 1, 3], child = new int[8];
        PermutationOperators.AlternatingPositionCrossover(a, b, child);
        Assert.Equal([0, 2, 1, 6, 4, 3, 5, 7], child);
        PermutationOperators.AlternatingPositionCrossover(b, a, child);
        Assert.Equal([2, 0, 6, 1, 4, 3, 5, 7], child);
    }

    [Fact]
    public void Edge_recombination_takes_nearly_all_edges_from_the_parents_and_ignores_direction()
    {
        const int n = 100, trials = 200;
        int foreign = 0;
        for (int t = 0; t < trials; t++)
        {
            var rng = new Rng(3, 0, (ulong)t);
            int[] a = Shuffled(n, ref rng), b = Shuffled(n, ref rng), child = new int[n];
            PermutationOperators.EdgeRecombinationCrossover(a, b, child, ref rng);
            var parents = Edges(a).Concat(Edges(b)).ToHashSet();
            foreign += Edges(child).Count(e => !parents.Contains(e));

            PermutationOperators.EdgeRecombinationCrossover(a, a.Reverse().ToArray(), child, ref rng);
            Assert.Equal(a, child);
        }
        Assert.True(foreign < 0.05 * n * trials, $"{foreign}"); // random parents share almost nothing: the hardest case
    }

    private static IEnumerable<(int, int)> Edges(int[] tour) =>
        tour.Select((v, i) => (v, w: tour[(i + 1) % tour.Length])).Select(e => (Math.Min(e.v, e.w), Math.Max(e.v, e.w)));

    [Fact]
    public void Displacement_reaches_every_exchange_of_neighbouring_sections_equally_often()
    {
        var counts = new Dictionary<string, int>();
        for (int t = 0; t < 10_000; t++)
        {
            var rng = new Rng(4, 0, (ulong)t);
            int[] p = [0, 1, 2, 3];
            SequenceOperators.Displacement<int>(p, 1f, ref rng);
            string key = string.Join("", p);
            counts[key] = counts.GetValueOrDefault(key) + 1;
        }
        // Three of the five cuts: 10 results, none of them the original.
        Assert.Equal(["0132", "0213", "0231", "0312", "1023", "1203", "1230", "2013", "2301", "3012"], counts.Keys.Order(StringComparer.Ordinal));
        Assert.All(counts.Values, c => Assert.InRange(c, 850, 1150));

        var r = new Rng(5);
        int[] one = [7], two = [0, 1];
        SequenceOperators.Displacement<int>(one, 1f, ref r); Assert.Equal([7], one);
        SequenceOperators.Displacement<int>(two, 0f, ref r); Assert.Equal([0, 1], two);
        SequenceOperators.Displacement<int>(two, 1f, ref r); Assert.Equal([1, 0], two);
    }

    [Fact]
    public void Or_opt_moves_a_section_of_one_to_three_items()
    {
        foreach (int n in new[] { 2, 3, 4, 5, 8 })
        {
            // Every result of the definition: take a section out, put it back elsewhere, in either direction.
            var expected = new HashSet<string>();
            int[] original = Enumerable.Range(0, n).ToArray();
            for (int length = 1; length <= Math.Min(3, n - 1); length++)
                for (int from = 0; from + length <= n; from++)
                    for (int to = 0; to + length <= n; to++)
                    {
                        if (to == from) continue;
                        var section = original[from..(from + length)];
                        var rest = original.Except(section).ToArray();
                        expected.Add(string.Join(",", rest[..to].Concat(section).Concat(rest[to..])));
                        expected.Add(string.Join(",", rest[..to].Concat(section.Reverse()).Concat(rest[to..])));
                    }
            Assert.DoesNotContain(string.Join(",", original), expected);

            var seen = new HashSet<string>();
            for (int t = 0; t < 20_000; t++)
            {
                var rng = new Rng(8, (ulong)n, (ulong)t);
                var p = (int[])original.Clone();
                SequenceOperators.OrOpt<int>(p, 1f, ref rng);
                seen.Add(string.Join(",", p));
            }
            Assert.Equal(expected.Order(StringComparer.Ordinal), seen.Order(StringComparer.Ordinal));
        }

        var r = new Rng(9);
        int[] one = [7], two = [0, 1];
        SequenceOperators.OrOpt<int>(one, 1f, ref r); Assert.Equal([7], one);
        SequenceOperators.OrOpt<int>(two, 0f, ref r); Assert.Equal([0, 1], two);
    }

    [Fact]
    public void A_mix_mutates_at_the_rate_and_picks_by_weight()
    {
        const int trials = 20_000;
        var storage = PopulationStorage.For<MixedMutations>(1);
        var g = storage.View<MixedMutations>(0);
        int changed = 0, two = 0;
        for (int t = 0; t < trials; t++)
        {
            for (int i = 0; i < 10; i++) g.Order[i] = i;
            var rng = new Rng(10, 0, (ulong)t);
            MixedMutations.Mutate(g, 0.4f, ref rng);
            int moved = 0;
            for (int i = 0; i < 10; i++) if (g.Order[i] != i) moved++;
            if (moved > 0) changed++;
            if (moved == 2) two++;
        }
        Assert.InRange(changed / (double)trials, 0.38, 0.42);
        // A swap moves two items; a displacement does so for 9 of its 165 moves: 3/4 + 1/4 * 9/165 = 0.764.
        Assert.InRange(two / (double)changed, 0.744, 0.784);
    }

    [Fact]
    public void Polynomial_mutation_has_the_distribution_of_its_index()
    {
        // In the middle of [0, 1] the bounds hardly matter for eta = 20: E|step| = 1 / (eta + 2).
        var rng = new Rng(6);
        foreach (int n in new[] { 1, 1000 }) // both loops: one draw per gene, and geometric skips
        {
            double sum = 0, absolute = 0;
            for (int t = 0; t < 100_000 / n; t++)
            {
                var x = new double[n];
                x.AsSpan().Fill(0.5);
                RealOperators.Polynomial<double>(x, 0, 1, 20, 1f, ref rng);
                foreach (double v in x) { sum += v - 0.5; absolute += Math.Abs(v - 0.5); }
            }
            Assert.InRange(sum / 100_000, -0.001, 0.001);
            Assert.InRange(absolute / 100_000, 0.97 / 22, 1.03 / 22);
        }
    }

    [Fact]
    public void Polynomial_mutation_stays_inside_the_domain_and_follows_the_rate()
    {
        var rng = new Rng(7);
        void Check<T>(T min, T max) where T : unmanaged, System.Numerics.IBinaryFloatingPointIeee754<T>
        {
            foreach (double eta in new[] { 0.0, 1, 20, 1000 })
                foreach (T start in new[] { min, max, min / T.CreateChecked(2) + max / T.CreateChecked(2) })
                {
                    var x = new T[500];
                    x.AsSpan().Fill(start);
                    RealOperators.Polynomial<T>(x, min, max, T.CreateChecked(eta), 1f, ref rng);
                    Assert.All(x, v => Assert.True(T.IsFinite(v) && v >= min && v <= max, $"{v}"));
                    if (min < max) Assert.Contains(x, v => v != start);
                }
        }
        Check(-1f, 1f); Check(0.0, 1.0); Check(3f, 3f);
        Check(-1.7e38f, 1.7e38f); Check(-double.MaxValue, double.MaxValue); Check(0, double.MaxValue);

        var genes = new double[100_000];
        genes.AsSpan().Fill(0.5);
        RealOperators.Polynomial<double>(genes, 0, 1, 20, 0.1f, ref rng);
        Assert.InRange(genes.Count(v => v != 0.5), 9_500, 10_500);
    }
}
