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
