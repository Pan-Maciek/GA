namespace GA.Tests;

public enum Turn : byte { Left = 1, Right = 2, Straight = 3 }

public record struct Waypoint(float X, float Y);

/// <summary>Fields of different types: bred field by field.</summary>
public record struct Rule([Domain(0, 9)] int Threshold, [Domain(0, 1)] float Weight, Turn Action);

/// <summary>A [Random] item: X always repeats Y.</summary>
public record struct Twin(float X, float Y)
{
    [Random] public static Twin Create(ref Rng rng) { float v = rng.NextFloat(); return new Twin(v, v); }
}

[Genome]
public readonly ref partial struct Route
{
    [Gene(MinLength = 1, MaxLength = 50), Domain(0, 999)]
    public partial Span<int> Stops { get; }
}

/// <summary>Every kind of item a variable-length gene accepts, with the non-default operators.</summary>
[Genome]
public readonly ref partial struct Lists
{
    [Gene(MinLength = 2, MaxLength = 12), Domain(-5, 5), BlendCrossover] public partial Span<double> Reals { get; }
    [Gene(MaxLength = 9), Domain(-1, 1), UniformCrossover] public partial ReadOnlySpan<Waypoint> Points { get; }
    [Gene(MinLength = 1, MaxLength = 7), TwoPointCrossover] public partial Span<Turn> Turns { get; }
    [Gene(MinLength = 3, MaxLength = 6)] public partial Span<Rule> Rules { get; }
    [Gene(MaxLength = 5), Domain(0, 1), RandomResetMutation, LengthMutation(Insert = 0.5, Delete = 0.5)] public partial Span<Twin> Twins { get; }
    [Gene(MinLength = 4, MaxLength = 10), Domain(0, 100), SwapMutation, LengthMutation(Insert = 0, Delete = 0)] public partial Span<short> Fixed { get; }
    [Gene, Domain(0, 1)] public partial ref float Plain { get; }
}

[Problem]
public sealed partial class RouteTarget(int target)
{
    /// <summary>Wants <c>target</c> stops, each as large as possible.</summary>
    [Fitness(Goal.Minimize)]
    public float Error(Route route)
    {
        float error = 1000 * Math.Abs(route.Stops.Length - target);
        foreach (int stop in route.Stops) error += 999 - stop;
        return error;
    }
}

[Problem]
public sealed partial class ListsProblem
{
    [Fitness] public float F(Lists g) => g.Reals.Length + g.Rules.Length - g.Turns.Length;
}

public class VariableLengthTests
{
    [Fact]
    public void The_record_holds_the_length_and_room_for_MaxLength_items()
    {
        Assert.Equal(50, Route.StopsMaxLength);
        Assert.Equal(4 + 50 * 4 + 4, Route.RecordSize); // length, 50 ints, padding to 8
        Assert.Equal(50 + 1, Route.GeneCount);           // the items and the length mutation
        Assert.Equal(12, Lists.RealsMaxLength);
        Assert.Equal(6, Lists.RulesMaxLength);
    }

    [Fact]
    public void SetLength_validates_clears_dropped_items_and_exposes_zeros()
    {
        var storage = PopulationStorage.For<Route>(1);
        var route = storage.View<Route>(0);
        var rng = new Rng(3);
        Route.Randomize(route, ref rng);

        route.SetStopsLength(5);
        for (int i = 0; i < 5; i++) route.Stops[i] = 100 + i;
        Assert.Equal(5, route.Stops.Length);
        Assert.Throws<ArgumentOutOfRangeException>(() => storage.View<Route>(0).SetStopsLength(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => storage.View<Route>(0).SetStopsLength(51));

        route.SetStopsLength(2);
        Assert.Equal([100, 101], route.Stops.ToArray());
        route.SetStopsLength(50);
        Assert.Equal([100, 101], route.Stops[..2].ToArray());
        Assert.All(route.Stops[2..].ToArray(), v => Assert.Equal(0, v));
    }

    /// <summary>Every live value lies in its domain, and the bytes past the length are zero.</summary>
    private static void CheckRoute(Route route)
    {
        Assert.InRange(route.Stops.Length, 1, 50);
        foreach (int stop in route.Stops) Assert.InRange(stop, 0, 999);
        var copy = PopulationStorage.For<Route>(1);
        var view = copy.View<Route>(0);
        route.CopyTo(view);
        int length = view.Stops.Length;
        view.SetStopsLength(50);
        Assert.All(view.Stops[length..].ToArray(), v => Assert.Equal(0, v));
    }

    [Fact]
    public void Evolution_keeps_lengths_in_range_and_tails_zero_and_reaches_the_target_length()
    {
        var ga = new GeneticAlgorithm<Route>(new RouteTarget(30), o => o with { Seed = 7, PopulationSize = 100 });
        var lengths = new HashSet<int>();
        for (int generation = 0; generation < 300; generation++)
        {
            for (int i = 0; i < ga.PopulationSize; i++)
            {
                CheckRoute(ga[i]);
                lengths.Add(ga[i].Stops.Length);
            }
            ga.Step();
        }
        Assert.True(lengths.Count > 20, $"only {lengths.Count} lengths seen");
        Assert.Equal(30, ga.Best.Stops.Length);
    }

    [Fact]
    public void Every_kind_of_item_evolves_within_its_bounds()
    {
        var ga = new GeneticAlgorithm<Lists>(new ListsProblem(), o => o with { Seed = 2, PopulationSize = 60 });
        for (int generation = 0; generation < 150; generation++)
        {
            for (int i = 0; i < ga.PopulationSize; i++)
            {
                var g = ga[i];
                Assert.InRange(g.Reals.Length, 2, 12);
                Assert.All(g.Reals.ToArray(), v => Assert.InRange(v, -5, 5));
                Assert.InRange(g.Points.Length, 0, 9);
                Assert.All(g.Points.ToArray(), p => { Assert.InRange(p.X, -1, 1); Assert.InRange(p.Y, -1, 1); });
                Assert.InRange(g.Turns.Length, 1, 7);
                Assert.All(g.Turns.ToArray(), t => Assert.True(Enum.IsDefined(t)));
                Assert.InRange(g.Rules.Length, 3, 6);
                Assert.All(g.Rules.ToArray(), r =>
                {
                    Assert.InRange(r.Threshold, 0, 9);
                    Assert.InRange(r.Weight, 0, 1);
                    Assert.True(Enum.IsDefined(r.Action));
                });
                Assert.InRange(g.Twins.Length, 0, 5);
                Assert.All(g.Twins.ToArray(), t => Assert.Equal(t.X, t.Y));
                Assert.InRange(g.Fixed.Length, 4, 10);
            }
            ga.Step();
        }
        // The fitness wants many reals and rules and few turns.
        Assert.Equal(12, ga.Best.Reals.Length);
        Assert.Equal(6, ga.Best.Rules.Length);
        Assert.Equal(1, ga.Best.Turns.Length);
    }

    [Fact]
    public void Without_length_mutation_a_lone_individual_keeps_its_length()
    {
        // Mutation alone (no crossover partner of another length) cannot change Fixed.
        var storage = PopulationStorage.For<Lists>(1);
        var g = storage.View<Lists>(0);
        var rng = new Rng(5);
        Lists.Randomize(g, ref rng);
        int length = g.Fixed.Length;
        for (int i = 0; i < 1000; i++) Lists.Mutate(g, 1f, ref rng);
        Assert.Equal(length, g.Fixed.Length);
    }

    [Fact]
    public void Initial_lengths_are_uniform()
    {
        var storage = PopulationStorage.For<Route>(1);
        var rng = new Rng(11);
        var counts = new int[51];
        for (int i = 0; i < 50_000; i++)
        {
            Route.Randomize(storage.View<Route>(0), ref rng);
            counts[storage.View<Route>(0).Stops.Length]++;
        }
        Assert.Equal(0, counts[0]);
        Assert.All(counts[1..], n => Assert.InRange(n, 1000 * 0.85, 1000 * 1.15));
    }

    [Fact]
    public void Seeded_runs_are_the_same_in_parallel_and_sequentially()
    {
        GeneticAlgorithm<Lists> Run(bool parallel)
        {
            var ga = new GeneticAlgorithm<Lists>(new ListsProblem(), o => o with { Seed = 9, PopulationSize = 64, Parallel = parallel });
            for (int i = 0; i < 40; i++) ga.Step();
            return ga;
        }
        var a = Run(true);
        var b = Run(false);
        for (int i = 0; i < a.PopulationSize; i++) Assert.Equal(a[i].ToString(), b[i].ToString());
    }

    // ---- operators --------------------------------------------------------------------------

    [Theory]
    [InlineData(0, 10)]
    [InlineData(3, 8)]
    [InlineData(5, 5)]
    public void Cut_and_splice_keeps_the_length_in_range_and_moves_whole_runs(int min, int max)
    {
        var rng = new Rng(1);
        var lengths = new HashSet<int>();
        for (int round = 0; round < 5000; round++)
        {
            int la = min + rng.NextInt(max - min + 1), lb = min + rng.NextInt(max - min + 1);
            var a = Enumerable.Range(1, la).ToArray();
            var b = Enumerable.Range(101, lb).ToArray();
            var child = Enumerable.Repeat(-1, max).ToArray();
            int n = VariableLengthOperators.CutAndSplice<int>(a, b, child, min, ref rng);
            Assert.InRange(n, min, max);
            lengths.Add(n);
            // A prefix of a, then a suffix of b, then zeros.
            int i = 0;
            while (i < n && child[i] < 100) { Assert.Equal(i + 1, child[i]); i++; }
            int j = lb - (n - i);
            for (int k = i; k < n; k++) Assert.Equal(b[j + k - i], child[k]);
            Assert.All(child[n..], v => Assert.Equal(0, v));
        }
        Assert.Equal(max - min + 1, lengths.Count);
    }

    [Fact]
    public void Cut_and_splice_is_alias_safe()
    {
        var rng = new Rng(4);
        for (int round = 0; round < 2000; round++)
        {
            var a = Enumerable.Range(1, 1 + rng.NextInt(8)).Concat(Enumerable.Repeat(0, 10)).Take(10).ToArray();
            int la = a.Count(v => v != 0);
            var b = Enumerable.Range(101, 1 + rng.NextInt(8)).Concat(Enumerable.Repeat(0, 10)).Take(10).ToArray();
            int lb = b.Count(v => v != 0);
            var copy = b.ToArray();
            var expectedRng = rng;
            var expected = new int[10];
            int n = VariableLengthOperators.CutAndSplice<int>(a.AsSpan(0, la), copy.AsSpan(0, lb), expected, 1, ref expectedRng);
            int m = VariableLengthOperators.CutAndSplice<int>(a.AsSpan(0, la), b.AsSpan(0, lb), b, 1, ref rng); // the child is b
            Assert.Equal(n, m);
            Assert.Equal(expected, b);
        }
    }

    [Fact]
    public void Insert_and_delete_shift_items_and_keep_the_tail_zero()
    {
        var rng = new Rng(2);
        int[] items = [1, 2, 3, 0, 0];
        int length = 3;
        int at = VariableLengthOperators.Insert<int>(items, ref length, ref rng);
        Assert.Equal(4, length);
        Assert.Equal(0, items[at]);
        Assert.Equal([1, 2, 3], items[..4].Where((_, i) => i != at).ToArray());
        Assert.Equal(0, items[4]);

        items[at] = 9;
        VariableLengthOperators.Delete<int>(items, ref length, ref rng);
        Assert.Equal(3, length);
        Assert.Equal([0, 0], items[3..]);
        Assert.True(new[] { 1, 2, 3, 9 }.Except(items[..3]).Count() == 1);
    }

    // ---- generator --------------------------------------------------------------------------

    [Theory]
    [InlineData("[Gene(Length = 3, MaxLength = 5), Domain(0, 1)] public partial Span<float> X { get; }")]
    [InlineData("[Gene(MinLength = 2), Domain(0, 1)] public partial Span<float> X { get; }")]
    [InlineData("[Gene(MaxLength = 0), Domain(0, 1)] public partial Span<float> X { get; }")]
    [InlineData("[Gene(MinLength = 6, MaxLength = 5), Domain(0, 1)] public partial Span<float> X { get; }")]
    [InlineData("[Gene(MinLength = -1, MaxLength = 5), Domain(0, 1)] public partial Span<float> X { get; }")]
    [InlineData("[Gene(MaxLength = 5), Domain(0, 1)] public partial ref float X { get; }")]
    [InlineData("[Gene(MaxLength = 5), Domain(0, 1)] public partial float X { get; set; }")]
    [InlineData("[Permutation, Gene(MaxLength = 5)] public partial Span<int> X { get; }")]
    [InlineData("[Binary, Gene(MaxLength = 5), Domain(0, 1)] public partial float X { get; set; }")]
    [InlineData("[Gene(MaxLength = 5)] public partial BitSet X { get; }")]
    [InlineData("[Gene(MaxLength = 5)] public partial GenomeSpan<C> X { get; }")]
    [InlineData("[Gene(Length = 5), Domain(0, 1), LengthMutation] public partial Span<float> X { get; }")]
    [InlineData("[Gene(MaxLength = 5), Domain(0, 1), LengthMutation(Insert = 1.5)] public partial Span<float> X { get; }")]
    public void Invalid_variable_length_genes_are_reported(string gene)
    {
        var result = GeneratorTests.Run("[Genome] public ref partial struct C { [Gene, Domain(0, 1)] public partial ref float Y { get; } } " +
                                        "[Genome] public ref partial struct G { " + gene + " }");
        Assert.Equal("GA059", Assert.Single(result.GeneratorDiagnostics).Id);
        Assert.Empty(result.CompilationErrors);
    }

    [Theory]
    [InlineData("[Gene(MaxLength = 5), Domain(0, 1), Mutation<M>] public partial Span<float> X { get; }")]
    [InlineData("[Gene(MaxLength = 5), Domain(0, 1), Crossover<M>] public partial Span<float> X { get; }")]
    [InlineData("[Gene(MaxLength = 5), Domain(0, 9), OrderCrossover] public partial Span<int> X { get; }")]
    public void Custom_and_permutation_operators_are_reported(string gene)
    {
        var result = GeneratorTests.Run("""
            public struct M : IMutation<float>, ICrossover<float>
            {
                public static void Mutate(Span<float> genes, float min, float max, float rate, ref Rng rng) { }
                public static void Crossover(ReadOnlySpan<float> a, ReadOnlySpan<float> b, Span<float> child, float min, float max, ref Rng rng) { }
            }
            """ + "[Genome] public ref partial struct G { " + gene + " }");
        Assert.Equal("GA060", Assert.Single(result.GeneratorDiagnostics).Id);
    }

    [Theory]
    [InlineData("public void SetXLength(int n) { }")]
    [InlineData("public const int XMaxLength = 3;")]
    public void The_generated_names_are_reserved(string member)
    {
        var result = GeneratorTests.Run("[Genome] public ref partial struct G { [Gene(MaxLength = 5), Domain(0, 1)] public partial Span<float> X { get; } " + member + " }");
        Assert.Contains(result.GeneratorDiagnostics, d => d.Id == "GA018");
    }

    [Fact]
    public void The_layout_hash_depends_on_the_length_range()
    {
        static string Source(string gene) => GeneratorTests.Run("[Genome] public ref partial struct G { " + gene + " }").Sources.Single(s => s.Contains("LayoutHash"))
            .Split('\n').Single(l => l.Contains("LayoutHash =>"));
        string a = Source("[Gene(MaxLength = 5), Domain(0, 1)] public partial Span<float> X { get; }");
        string b = Source("[Gene(MinLength = 1, MaxLength = 5), Domain(0, 1)] public partial Span<float> X { get; }");
        Assert.NotEqual(a, b);
    }

    [Fact]
    public void Genes_in_any_order_compile_without_warnings()
    {
        var result = GeneratorTests.Run("""
            public record struct R([Domain(0, 9)] int A, float B) { [Random] public static R Make(ref Rng rng) => new(rng.NextInt(10), rng.NextFloat()); }
            [Genome] public readonly ref partial struct G
            {
                [Gene(MaxLength = 3), Domain(0, 1)] public partial Span<double> D { get; }
                [Gene, Domain(0, 1)] public partial ref byte One { get; }
                [Gene(MinLength = 1, MaxLength = 4), RandomResetMutation] public partial Span<R> Items { get; }
                [Gene(MaxLength = 2, MutationRateFactor = 0), Domain(0, 1), SbxCrossover, PolynomialMutation] public partial Span<float> F { get; }
                [Fitness] public float Fit() => D.Length + Items.Length;
            }
            """);
        Assert.Empty(result.GeneratorDiagnostics);
        Assert.Empty(result.CompilationErrors);
        Assert.Empty(result.CompilationWarnings);
    }
}
