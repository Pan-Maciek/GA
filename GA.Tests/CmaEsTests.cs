namespace GA.Tests;

/// <summary>Rosenbrock: a curved valley with the optimum at (1, 1, ...); the numbers depend on each other.</summary>
[Genome]
public readonly ref partial struct Valley
{
    [Gene(Length = 8), Domain(-5, 5)] public partial Span<double> X { get; }

    [Fitness(Goal.Minimize)]
    public double Rosenbrock()
    {
        double sum = 0;
        for (int i = 0; i + 1 < X.Length; i++) sum += 100 * Math.Pow(X[i + 1] - X[i] * X[i], 2) + Math.Pow(1 - X[i], 2);
        return sum;
    }
}

public record struct Spot(float X, float Y);

public record struct Part([property: Domain(0, 1)] float Size, [property: Domain(-100, 100)] double Weight);

[Genome]
public readonly ref partial struct RealChild
{
    [Gene, Domain(10, 20)] public partial double A { get; set; }
    [Gene(Length = 2), Domain(-1, 1)] public partial Span<float> B { get; }
}

/// <summary>Every shape a real gene can have: 3 + 4 + 1 + 1 + 6 + 3 + 6 = 24 numbers.</summary>
[Genome]
public readonly ref partial struct AllReals
{
    [Gene(Length = 3), Domain(-2, 2)] public partial Span<double> Doubles { get; }
    [Gene(Length = 2), Domain(0, 50)] public partial Span<Spot> Spots { get; }
    [Gene, Domain(1, 3)] public partial ref float Ref { get; }
    [Gene, Domain(-1e300, 1e300)] public partial double Huge { get; set; }
    [Gene(Length = 3)] public partial Span<Part> Parts { get; }
    [Gene] public partial RealChild Child { get; }
    [Gene(Length = 2)] public partial GenomeSpan<RealChild> Children { get; }

    [Fitness(Goal.Minimize)] public double Zero() => 0;
}

[Genome]
public readonly ref partial struct SizedReals
{
    [Gene(Length = Gene.Runtime), Domain(-4, 4)] public partial Span<double> X { get; }
    [Gene(Length = Gene.Runtime), Domain(-4, 4)] public partial Span<Spot> S { get; }
    [Gene, Domain(-4, 4)] public partial float Y { get; set; }

    [Fitness(Goal.Minimize)]
    public double Sum()
    {
        double sum = Y * Y;
        foreach (double x in X) sum += x * x;
        foreach (var s in S) sum += s.X * s.X + s.Y * s.Y;
        return sum;
    }
}

[Genome]
public readonly ref partial struct Point2
{
    [Gene(Length = 2), Domain(-5, 5)] public partial Span<double> X { get; }
}

/// <summary>Constrained: the nearest point to (3, 3) with x + y at most 2 is (1, 1).</summary>
[Problem]
public sealed partial class HalfPlane
{
    [Fitness(Goal.Minimize)] public double Distance(Point2 p) => Math.Pow(p.X[0] - 3, 2) + Math.Pow(p.X[1] - 3, 2);
    [Constraint] public double Side(Point2 p) => Math.Max(0, p.X[0] + p.X[1] - 2);
}

/// <summary>The optimum lies outside the domain, so the best allowed point is the corner (5, -5).</summary>
[Problem]
public sealed partial class Corner
{
    [Fitness(Goal.Minimize)] public double Slope(Point2 p) => Math.Pow(p.X[0] - 9, 2) + Math.Pow(p.X[1] + 7, 2);
}

/// <summary>Starts at the optimum, allows only whole numbers and can be made to fail.</summary>
[Problem]
public sealed partial class SeededGrid
{
    public bool Fail;

    [Initialize] public void Start(Point2 p, int index) { if (index == 0) (p.X[0], p.X[1]) = (3, -2); }
    [Repair] public void Round(Point2 p) { foreach (ref double x in p.X) x = Math.Round(x); }

    [Fitness(Goal.Maximize)]
    public double Closeness(Point2 p)
        => Fail ? throw new InvalidOperationException("boom") : -Math.Abs(p.X[0] - 3) - Math.Abs(p.X[1] + 2);
}

/// <summary>Many local optima, the best one at 0.</summary>
[Problem]
public sealed partial class Bumpy
{
    [Fitness(Goal.Minimize)]
    public double Rastrigin(Valley g)
    {
        double sum = 0;
        foreach (double x in g.X) sum += x * x - 10 * Math.Cos(2 * Math.PI * x) + 10;
        return sum;
    }
}

[Problem]
public sealed partial class FlatReals
{
    [Fitness] public double Zero(Point2 p) => 0;
}

public class CmaEsTests
{
    [Fact]
    public void It_learns_a_curved_valley_and_agrees_with_the_genes()
    {
        for (ulong seed = 0; seed < 5; seed++)
        {
            var cma = CmaEs.Create<Valley>(new CmaOptions { Seed = seed });
            Assert.Equal(10, cma.PopulationSize); // 4 + 3 ln 8
            cma.Run(5000, e => e.BestFitness < 1e-10);
            Assert.True(cma.BestFitness < 1e-10, $"seed {seed}: {cma.BestFitness}");
            Assert.All(cma.Best.X.ToArray(), x => Assert.Equal(1, x, 1e-3));
            Assert.Equal(cma.Best.Rosenbrock(), cma.BestFitness);
            for (int i = 0; i < cma.PopulationSize; i++) Assert.Equal(cma[i].Rosenbrock(), cma.GetFitness(i));
            Assert.True(cma.AxisRatio > 3);
        }
    }

    [Fact]
    public void Results_do_not_depend_on_threads_or_on_how_the_run_is_split()
    {
        CmaEs<Valley> New(bool parallel) => new(new Bumpy(), new CmaOptions { Seed = 7, Parallel = parallel });
        CmaEs<Valley> a = New(false), b = New(true);
        a.Run(1200);
        for (int i = 0; i < 1200; i++) b.Step();
        Assert.True(a.Restarts > 0);
        Assert.Equal(a.Scores.ToArray(), b.Scores.ToArray());
        Assert.Equal((a.Restarts, a.Evaluations, a.BestFitness, a.StepSize), (b.Restarts, b.Evaluations, b.BestFitness, b.StepSize));
    }

    [Fact]
    public void Restarts_grow_the_population_and_find_the_global_optimum()
    {
        var cma = new CmaEs<Valley>(new Bumpy(), new CmaOptions { Seed = 3 });
        int size = cma.PopulationSize;
        double best = cma.BestFitness;
        cma.GenerationCompleted += e =>
        {
            Assert.True(e.BestFitness <= best);
            best = e.BestFitness;
        };
        for (int i = 0; i < 5000 && cma.BestFitness > 1e-9; i++)
        {
            int next = cma.NextPopulationSize, restarts = cma.Restarts;
            long evaluations = cma.Evaluations;
            cma.Step();
            Assert.Equal(next, cma.PopulationSize);
            Assert.Equal(evaluations + next, cma.Evaluations);
            if (cma.Restarts > restarts) size *= 2;
            Assert.Equal(size, cma.PopulationSize);
        }
        Assert.True(cma.BestFitness <= 1e-9 && cma.Restarts > 0, $"{cma.BestFitness} after {cma.Restarts} restarts");
    }

    [Fact]
    public void Without_restarts_it_reports_that_it_has_converged_and_stays_usable()
    {
        var cma = CmaEs.Create<Valley>(o => o with { Seed = 1, Restart = false });
        Assert.Equal(StopReason.Condition, cma.Run(20_000, e => e.HasConverged));
        Assert.True(cma.BestFitness < 1e-9);
        cma.Run(2000);
        Assert.Equal((0, 10), (cma.Restarts, cma.PopulationSize));
        Assert.True(double.IsFinite(cma.StepSize));
        Assert.All(cma[0].X.ToArray(), x => Assert.InRange(x, -5, 5));
    }

    [Fact]
    public void A_flat_fitness_counts_as_converged()
    {
        var cma = new CmaEs<Point2>(new FlatReals(), new CmaOptions { Seed = 1 });
        cma.Run(400);
        Assert.InRange(cma.Restarts, 3, 40);
    }

    [Fact]
    public void An_optimum_in_a_corner_of_the_domain_is_found()
    {
        var cma = new CmaEs<Point2>(new Corner(), new CmaOptions { Seed = 2 });
        cma.Run(200);
        Assert.Equal(5, cma.Best.X[0], 1e-6);
        Assert.Equal(-5, cma.Best.X[1], 1e-6);
    }

    [Fact]
    public void Constraints_come_first()
    {
        var cma = new CmaEs<Point2>(new HalfPlane(), new CmaOptions { Seed = 2 });
        cma.Run(400);
        Assert.True(cma.BestIsFeasible);
        Assert.Equal(1, cma.Best.X[0], 1e-2);
        Assert.Equal(1, cma.Best.X[1], 1e-2);
    }

    [Fact]
    public void Initialize_and_Repair_are_used_and_a_failed_generation_can_be_repeated()
    {
        var problem = new SeededGrid();
        var cma = new CmaEs<Point2>(problem, new CmaOptions { Seed = 2, InitialStepSize = 0.05 });
        Assert.Equal(0, cma.BestFitness);
        Assert.Equal(3, cma.Best.X[0]);
        cma.Run(5);
        var reference = new CmaEs<Point2>(new SeededGrid(), new CmaOptions { Seed = 2, InitialStepSize = 0.05 });
        reference.Run(6);

        problem.Fail = true;
        var before = cma.Scores.ToArray();
        Assert.Throws<EvaluationException>(() => cma.Step());
        Assert.Equal(before, cma.Scores.ToArray());
        problem.Fail = false;
        cma.Step();
        Assert.Equal(reference.Scores.ToArray(), cma.Scores.ToArray());
        for (int i = 0; i < cma.PopulationSize; i++) Assert.All(cma[i].X.ToArray(), x => Assert.Equal(Math.Round(x), x));
    }

    private static int Count<T>(GenomeShape? shape = null) where T : IRealGenome<T>, allows ref struct => T.CoordinateCount(shape);
    private static void Get<T>(T genome, Span<double> x) where T : IRealGenome<T>, allows ref struct => T.GetCoordinates(genome, x);
    private static void Set<T>(T genome, ReadOnlySpan<double> x) where T : IRealGenome<T>, allows ref struct => T.SetCoordinates(genome, x);

    [Fact]
    public void Coordinates_cover_every_number_once_scaled_by_its_domain()
    {
        Assert.Equal(24, Count<AllReals>());
        var g = PopulationStorage.For<AllReals>(1).View<AllReals>(0);
        var x = new double[24];
        Array.Fill(x, 1);
        Set(g, x);
        Assert.Equal([2, 2, 2], g.Doubles.ToArray());
        Assert.Equal(new Spot(50, 50), g.Spots[1]);
        Assert.Equal((3f, 1e300), (g.Ref, g.Huge));
        Assert.Equal(new Part(1, 100), g.Parts[2]);
        Assert.Equal((20.0, 1f), (g.Child.A, g.Children[1].B[1]));

        var random = new Random(1);
        for (int i = 0; i < x.Length; i++) x[i] = random.NextDouble();
        Set(g, x);
        var back = new double[24];
        Get(g, back);
        for (int i = 0; i < x.Length; i++) Assert.Equal(x[i], back[i], 1e-6);

        // Each coordinate moves exactly one number.
        string Text(AllReals v) => v.ToString()!;
        string before = Text(g);
        for (int i = 0; i < x.Length; i++)
        {
            var moved = (double[])x.Clone();
            moved[i] = 2; // clamped to the top of the domain
            Set(g, moved);
            Get(g, back);
            Assert.Equal(1, back[i], 1e-6);
            Assert.Equal(23, Enumerable.Range(0, 24).Count(k => Math.Abs(back[k] - x[k]) < 1e-6));
        }
        Set(g, x);
        Assert.Equal(before, Text(g));
    }

    [Fact]
    public void Genomes_sized_at_run_time_work()
    {
        var shape = new SizedReals.Shape(xLength: 5, sLength: 2);
        Assert.Equal(10, Count<SizedReals>(shape));
        var cma = CmaEs.Create<SizedReals>(shape, new CmaOptions { Seed = 1 });
        cma.Run(300);
        Assert.True(cma.BestFitness < 1e-8, $"{cma.BestFitness}");
        Assert.Equal(cma.BestFitness, cma.SnapshotBest().Fitness);
    }

    [Theory]
    [InlineData("[Gene, Domain(0, 1)] public partial float A { get; set; }", true)]
    [InlineData("[Gene(MaxLength = 4), Domain(0, 1)] public partial Span<float> A { get; }", false)]
    [InlineData("[Gene, Domain(0, 5)] public partial int A { get; set; }", false)]
    [InlineData("[Gene, Domain(0, 1)] public partial float B { get; set; } [Gene] public partial bool A { get; set; }", false)]
    [InlineData("[Binary, Gene, Domain(0, 1)] public partial float A { get; set; }", false)]
    [InlineData("[Gene] public partial Inner A { get; }", false)]
    public void Only_genomes_of_reals_get_the_interface(string genes, bool real)
    {
        var result = GeneratorTests.Run($$"""
            [Genome] public readonly ref partial struct Inner { [Gene, Domain(0, 5)] public partial int N { get; set; } }
            [Genome] public readonly ref partial struct G { {{genes}} }
            """);
        Assert.Empty(result.GeneratorDiagnostics);
        Assert.Empty(result.CompilationErrors);
        Assert.Equal(real, result.Sources.Any(s => s.Contains("IRealGenome<G>")));
        Assert.DoesNotContain(result.Sources, s => s.Contains("IRealGenome<Inner>"));
    }

    [Fact]
    public void Options_are_checked()
    {
        void Throws(Func<CmaOptions, CmaOptions> change) => Assert.Throws<ArgumentOutOfRangeException>(() => CmaEs.Create<Valley>(change));
        Throws(o => o with { PopulationSize = 3 });
        Throws(o => o with { InitialStepSize = 0 });
        Throws(o => o with { InitialStepSize = double.NaN });
        Throws(o => o with { PopulationGrowth = 0.5 });
        Throws(o => o with { MaxGenerations = -1 });
        Throws(o => o with { MaxDuration = TimeSpan.Zero });
        Throws(o => o with { MaxDegreeOfParallelism = 0 });
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(7)]
    [InlineData(40)]
    public void The_eigenvectors_are_orthonormal_and_rebuild_the_matrix(int n)
    {
        var random = new Random(n);
        foreach (int rank in new[] { n, 1, 0 }) // full rank, almost everything equal, zero
        {
            var a = new double[n * n];
            for (int r = 0; r < rank; r++)
            {
                var v = Enumerable.Range(0, n).Select(_ => random.NextDouble() - 0.5).ToArray();
                for (int i = 0; i < n * n; i++) a[i] += Math.Pow(10, r % 6 - 3) * v[i / n] * v[i % n];
            }
            var axes = (double[])a.Clone();
            var values = new double[n];
            Assert.True(SymmetricEigen.Decompose(axes, values, new double[n], n));
            for (int i = 0; i < n; i++)
            {
                for (int j = 0; j < n; j++)
                {
                    double dot = 0, rebuilt = 0;
                    for (int k = 0; k < n; k++)
                    {
                        dot += axes[i * n + k] * axes[j * n + k];
                        rebuilt += values[k] * axes[k * n + i] * axes[k * n + j];
                    }
                    Assert.Equal(i == j ? 1 : 0, dot, 1e-12);
                    Assert.Equal(a[i * n + j], rebuilt, 1e-10);
                }
            }
        }
        Assert.False(SymmetricEigen.Decompose([double.NaN], new double[1], new double[1], 1));
    }

    [Theory]
    [InlineData(0.25, 0.25)]
    [InlineData(-0.25, 0.25)]
    [InlineData(1.25, 0.75)]
    [InlineData(2.25, 0.25)]
    [InlineData(-3.5, 0.5)]
    public void Points_outside_the_domain_are_mirrored(double x, double expected) => Assert.Equal(expected, CmaDistribution.Mirror(x));
}

[Collection("AllocationRegression")]
public class CmaEsAllocationTests
{
    [Fact]
    public void Serial_steps_do_not_allocate()
    {
        var cma = CmaEs.Create<Valley>(o => o with { Seed = 1, Parallel = false, Restart = false });
        cma.Run(30);
        long before = GC.GetAllocatedBytesForCurrentThread();
        cma.Run(300);
        Assert.Equal(0, (GC.GetAllocatedBytesForCurrentThread() - before) / 300);
    }
}
