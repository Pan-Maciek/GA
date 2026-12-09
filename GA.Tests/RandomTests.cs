namespace GA.Tests;

public readonly record struct OnCircle(float X, float Y)
{
    [Random]
    public static OnCircle Create(ref Rng rng)
    {
        var (sin, cos) = MathF.SinCos(rng.NextFloat() * MathF.Tau);
        return new OnCircle(cos, sin);
    }

    public bool IsValid => MathF.Abs(X * X + Y * Y - 1) < 1e-4f;
}

/// <summary>Different field types, so bred field by field; Copy always repeats Number.</summary>
public record struct Tagged([Domain(0, 1000)] int Number, [Domain(0, 1000)] float Copy)
{
    [Random]
    internal static Tagged Create(ref Rng rng)
    {
        int n = rng.NextInt(1001);
        return new Tagged(n, n);
    }
}

[Genome]
public readonly ref partial struct RandomItems
{
    [Gene(Length = 6), Domain(-1, 1), RandomResetMutation, UniformCrossover] public partial Span<OnCircle> Points { get; }
    [Gene, Domain(-1, 1), RandomResetMutation, UniformCrossover] public partial ref OnCircle Single { get; }
    [Gene(Length = 5), RandomResetMutation] public partial Span<Tagged> Tags { get; }

    [Fitness] public double F() => Points[0].X;
}

/// <summary>Enough items that whole-item reset walks them with a geometric skip.</summary>
[Genome]
public readonly ref partial struct ManyRandomItems
{
    [Gene(Length = 64), Domain(-1, 1), RandomResetMutation] public partial Span<OnCircle> Points { get; }
    [Gene(Length = 40), RandomResetMutation] public partial Span<Tagged> Tags { get; }
    [Gene(MinLength = 20, MaxLength = 30), Domain(-1, 1), RandomResetMutation, LengthMutation(Insert = 0, Delete = 0)]
    public partial Span<OnCircle> Live { get; }
}

[Genome]
public readonly ref partial struct RandomChild
{
    [Gene, Domain(0, 100)] public partial ref int A { get; }
    [Gene, Domain(0, 100)] public partial ref int B { get; }

    [Random]
    private void Start(ref Rng rng)
    {
        Assert.Equal((0, 0), (A, B)); // nothing is randomized before
        A = 50;
        B = A + 1000 + rng.NextInt(5);
    }
}

[Genome]
public readonly ref partial struct RandomParent
{
    [Gene(Length = 3)] public partial GenomeSpan<RandomChild> Children { get; }
    [Gene, Domain(0, 9)] public partial ref int Own { get; }
}

[Problem]
public sealed partial class RandomProblem
{
    [Fitness] public double F(RandomParent g) => g.Own;

    [Workspace] private int[] CreateBuffer() => [7];

    [Random]
    public void Create(RandomParent g, ref Rng rng, int[] buffer)
    {
        Assert.Equal((0, 0), (g.Own, g.Children[0].B)); // nothing is randomized before, nested genomes included
        g.Own = 100 * buffer[0] + rng.NextInt(50);
        for (int c = 0; c < 2; c++) RandomChild.Randomize(g.Children[c], ref rng); // the third child is left alone
    }

    [Initialize]
    public void Seed(RandomParent g, int index)
    {
        if (index == 0) g.Own += 10_000; // sees what [Random] wrote
    }
}

public class RandomTests
{
    private static bool SameTags(RandomItems g)
    {
        foreach (var t in g.Tags)
            if (t.Number != t.Copy) return false;
        return true;
    }

    [Fact]
    public void Struct_items_are_created_by_their_random_method()
    {
        var ga = GeneticAlgorithm.Create<RandomItems>(o => o with { Seed = 1, PopulationSize = 50 });
        for (int i = 0; i < 50; i++)
        {
            Assert.All(ga[i].Points.ToArray(), p => Assert.True(p.IsValid));
            Assert.True(ga[i].Single.IsValid);
            Assert.True(SameTags(ga[i]));
        }
        Assert.NotEqual(ga[0].Points[0], ga[0].Points[1]);
        Assert.NotEqual(ga[0].Points[0], ga[1].Points[0]);
    }

    [Fact]
    public void Random_reset_replaces_whole_items()
    {
        var storage = PopulationStorage.For<RandomItems>(1);
        var g = storage.View<RandomItems>(0);
        var rng = new Rng(3);
        RandomItems.Randomize(g, ref rng);
        var points = g.Points.ToArray();
        var tags = g.Tags.ToArray();
        RandomItems.Mutate(g, 1f, ref rng);
        Assert.All(g.Points.ToArray(), p => Assert.True(p.IsValid));
        Assert.True(g.Single.IsValid);
        Assert.True(SameTags(g));
        Assert.All(points.Zip(g.Points.ToArray()), p => Assert.NotEqual(p.First, p.Second));
        Assert.NotEqual(tags, g.Tags.ToArray());

        points = g.Points.ToArray();
        RandomItems.Mutate(g, 0f, ref rng);
        Assert.Equal(points, g.Points.ToArray());
    }

    [Fact]
    public void Reset_probability_counts_the_scalars_of_an_item()
    {
        var storage = PopulationStorage.For<RandomItems>(1);
        var g = storage.View<RandomItems>(0);
        var rng = new Rng(4);
        RandomItems.Randomize(g, ref rng);
        int changed = 0, rounds = 5000;
        for (int r = 0; r < rounds; r++)
        {
            var before = g.Points.ToArray();
            RandomItems.Mutate(g, 0.1f, ref rng);
            for (int i = 0; i < before.Length; i++)
                if (before[i] != g.Points[i]) changed++;
        }
        Assert.InRange(changed / (6.0 * rounds), 0.18, 0.22); // 2 scalars x 0.1
    }

    [Fact]
    public void Reset_with_a_skip_replaces_each_item_with_the_probability_of_its_units()
    {
        var storage = PopulationStorage.For<ManyRandomItems>(1);
        var g = storage.View<ManyRandomItems>(0);
        var rng = new Rng(5);
        ManyRandomItems.Randomize(g, ref rng);
        int points = 0, tags = 0, live = 0, liveItems = 0, rounds = 2000;
        for (int r = 0; r < rounds; r++)
        {
            var (p, t, l) = (g.Points.ToArray(), g.Tags.ToArray(), g.Live.ToArray());
            ManyRandomItems.Mutate(g, 0.1f, ref rng);
            points += p.Zip(g.Points.ToArray()).Count(x => x.First != x.Second);
            tags += t.Zip(g.Tags.ToArray()).Count(x => x.First != x.Second);
            live += l.Zip(g.Live.ToArray()).Count(x => x.First != x.Second);
            liveItems += l.Length;
            Assert.InRange(g.Live.Length, 20, 30);
        }
        // 2 scalars x 0.1 per item; a replaced Tagged item can equal the old one by chance (1 in 1001).
        Assert.InRange(points / (64.0 * rounds), 0.19, 0.21);
        Assert.InRange(tags / (40.0 * rounds), 0.19, 0.21);
        Assert.InRange(live / (double)liveItems, 0.19, 0.21);
        Assert.All(g.Points.ToArray(), p => Assert.True(p.IsValid));
        Assert.All(g.Tags.ToArray(), t => Assert.Equal(t.Number, t.Copy));
    }

    [Fact]
    public void Reset_with_a_skip_agrees_between_the_rate_and_skip_overloads()
    {
        var store = PopulationStorage.For<ManyRandomItems>(2);
        var init = new Rng(9);
        ManyRandomItems.Randomize(store.View<ManyRandomItems>(0), ref init);
        store.CopyTo(0, store, 1);
        foreach (float rate in new[] { 0f, 0.01f, 0.25f, 0.6f, 1f })
        {
            var r1 = new Rng(44);
            var r2 = new Rng(44);
            ManyRandomItems.Mutate(store.View<ManyRandomItems>(0), rate, ref r1);
            ManyRandomItems.Mutate(store.View<ManyRandomItems>(1), new GeometricSkip(rate), ref r2);
            Assert.Equal(store.RecordBytes(0).ToArray(), store.RecordBytes(1).ToArray());
            Assert.Equal(r1.NextUInt64(), r2.NextUInt64());
        }
        // A rate of 0.6 gives each item (2 units) a probability above 1: every item is replaced.
        var g = store.View<ManyRandomItems>(0);
        var before = g.Points.ToArray();
        var rng = new Rng(1);
        ManyRandomItems.Mutate(g, 0.6f, ref rng);
        Assert.All(before.Zip(g.Points.ToArray()), x => Assert.NotEqual(x.First, x.Second));
    }

    [Fact]
    public void Genomes_and_problems_construct_everything_before_initialize()
    {
        var ga = new GeneticAlgorithm<RandomParent>(new RandomProblem(), o => o with { Seed = 2, PopulationSize = 40 });
        for (int i = 0; i < 40; i++)
        {
            Assert.InRange(ga[i].Own - (i == 0 ? 10_000 : 0), 700, 749);
            for (int c = 0; c < 2; c++)
                Assert.InRange(ga[i].Children[c].B - ga[i].Children[c].A, 1000, 1004);
            Assert.Equal((0, 0), (ga[i].Children[2].A, ga[i].Children[2].B));
        }
        Assert.True(Enumerable.Range(1, 39).Select(i => ga[i].Own).Distinct().Count() > 10);
    }

    [Fact]
    public void Parallel_runs_equal_sequential_runs()
    {
        GeneticAlgorithm<RandomItems> Run(bool parallel)
        {
            var ga = GeneticAlgorithm.Create<RandomItems>(o => o with { Seed = 5, PopulationSize = 300, Parallel = parallel });
            ga.Run(20);
            return ga;
        }
        var serial = Run(false);
        Assert.Equal(serial.Scores.ToArray(), Run(true).Scores.ToArray());
    }

    private const string GenomeOfP = "[Genome] public ref partial struct G { [Gene(Length = 2), Domain(0, 1)] public partial Span<P> X { get; } }";

    [Theory]
    [InlineData("public struct P { public float A, B; [Random] public P Create(ref Rng rng) => default; } " + GenomeOfP)]
    [InlineData("public struct P { public float A, B; [Random] public static float Create(ref Rng rng) => 0; } " + GenomeOfP)]
    [InlineData("public struct P { public float A, B; [Random] public static P Create() => default; } " + GenomeOfP)]
    [InlineData("public struct P { public float A, B; [Random] private static P Create(ref Rng rng) => default; } " + GenomeOfP)]
    [InlineData("public struct P { public float A, B; [Random] public static P C(ref Rng rng) => default; [Random] public static P D(ref Rng rng) => default; } " + GenomeOfP)]
    [InlineData("[Genome] public ref partial struct G { [Gene] public partial ref float X { get; } [Random] public static void C(ref Rng rng) { } }")]
    [InlineData("[Genome] public ref partial struct G { [Gene] public partial ref float X { get; } [Random] public void C() { } }")]
    [InlineData("[Genome] public ref partial struct G { [Gene] public partial ref float X { get; } [Random] public void C(ref Rng rng) { } [Random] public void D(ref Rng rng) { } }")]
    public void Invalid_methods_are_reported(string source)
    {
        var result = GeneratorTests.Run(source);
        Assert.Contains(result.GeneratorDiagnostics, d => d.Id == "GA055");
        Assert.Empty(result.CompilationErrors);
    }

    [Fact]
    public void Invalid_problem_methods_are_reported()
    {
        var result = GeneratorTests.Run("""
            [Genome] public ref partial struct G { [Gene] public partial ref float X { get; } }
            [Problem] public partial class P
            {
                [Fitness] public float F(G g) => g.X;
                [Random] public int C(G g, ref Rng rng) => 0;
            }
            """);
        Assert.Contains(result.GeneratorDiagnostics, d => d.Id == "GA035");
    }
}

[Collection("AllocationRegression")]
public class RandomAllocationTests
{
    [Fact]
    public void Steps_that_reset_items_do_not_allocate()
    {
        var ga = GeneticAlgorithm.Create<RandomItems>(o => o with { Seed = 5, PopulationSize = 300, Parallel = false });
        ga.Run(50);
        long before = GC.GetAllocatedBytesForCurrentThread();
        ga.Run(300);
        Assert.Equal(0, (GC.GetAllocatedBytesForCurrentThread() - before) / 300);
    }
}

public class ExponentialAndSkipTests
{
    [Fact]
    public void NextExponential_follows_Exp1()
    {
        const int N = 400_000;
        var rng = new Rng(31);
        var samples = new double[N];
        double sum = 0;
        for (int i = 0; i < N; i++)
        {
            double e = rng.NextExponential();
            Assert.True(e >= 0 && double.IsFinite(e));
            samples[i] = e;
            sum += e;
        }
        Assert.InRange(sum / N, 0.992, 1.008); // sd of the mean 0.0016
        Array.Sort(samples);
        // Kolmogorov–Smirnov distance against 1 - e^-x, over the bulk, the layer edges and the tail beyond R ≈ 7.7.
        double worst = 0;
        foreach (double x in new[] { 0.01, 0.05, 0.1, 0.3, 0.5, 0.75, 1, 1.5, 2, 3, 4, 5, 6, 7, 7.7, 8, 9, 10 })
        {
            double empirical = (double)LowerBound(samples, x) / N;
            worst = Math.Max(worst, Math.Abs(empirical - (1 - Math.Exp(-x))));
        }
        Assert.True(worst < 0.004, $"KS distance {worst}");
        double beyond8 = (double)(N - LowerBound(samples, 8)) / N;
        Assert.InRange(beyond8, Math.Exp(-8) - 1.5e-4, Math.Exp(-8) + 1.5e-4);

        static int LowerBound(double[] sorted, double x)
        {
            int i = Array.BinarySearch(sorted, x);
            return i < 0 ? ~i : i;
        }
    }

    [Theory]
    [InlineData(0.3f)]
    [InlineData(0.02f)]
    public void Skips_are_geometric(float rate)
    {
        const int N = 300_000;
        var skip = new GeometricSkip(rate);
        var rng = new Rng(32);
        var counts = new int[8];
        for (int i = 0; i < N; i++)
        {
            int k = skip.Next(ref rng);
            if (k < counts.Length) counts[k]++;
        }
        for (int k = 0; k < counts.Length; k++)
        {
            double p = rate * Math.Pow(1 - rate, k), sd = Math.Sqrt(N * p * (1 - p));
            Assert.InRange(counts[k], N * p - 5 * sd, N * p + 5 * sd);
        }
    }
}
