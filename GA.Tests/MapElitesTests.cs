namespace GA.Tests;

// ---- Quality-Diversity test genomes & problems ----------------------------------------------

/// <summary>10-joint planar robotic arm (classic MAP-Elites benchmark).</summary>
[Genome]
public readonly ref partial struct PlanarArm
{
    [Gene(Length = 10), Domain(-Math.PI, Math.PI)]
    public partial Span<double> Angles { get; }
}

public readonly record struct ArmResult(
    [Fitness(Goal.Minimize)] double AngleVariance,
    [Descriptor(-1, 1, Bins = 15)] double TipX,
    [Descriptor(-1, 1, Bins = 15)] double TipY);

[Problem]
public sealed partial class PlanarArmProblem
{
    [Evaluate]
    public ArmResult Evaluate(PlanarArm arm)
    {
        var angles = arm.Angles;
        double linkLen = 1.0 / angles.Length;
        double x = 0, y = 0, cumulative = 0, mean = 0;
        for (int i = 0; i < angles.Length; i++)
        {
            double a = angles[i];
            mean += a;
            cumulative += a;
            x += linkLen * Math.Cos(cumulative);
            y += linkLen * Math.Sin(cumulative);
        }
        mean /= angles.Length;
        double variance = 0;
        for (int i = 0; i < angles.Length; i++)
        {
            double d = angles[i] - mean;
            variance += d * d;
        }
        variance /= angles.Length;
        return new(variance, x, y);
    }
}

/// <summary>Constrained 2D QD problem with Maximize fitness, workspace, repair, initialize, and separate constraint.</summary>
public readonly record struct ConstrainedQdResult(
    [Fitness(Goal.Maximize)] float Value,
    [Descriptor(0, 10, Bins = 5)] int First,
    [Descriptor(0, 10, Bins = 5)] int Second,
    [Constraint] double OverSum);

[Problem]
public sealed partial class ConstrainedQdProblem
{
    public int Calls, Repairs, Initialized;

    [Workspace] private static int[] Scratch() => new int[4];

    [Options]
    public GaOptions Defaults(GaOptions defaults) => defaults with { PopulationSize = 32, MaxGenerations = 80 };

    [Initialize]
    public void Seed(Counts g, int index)
    {
        Interlocked.Increment(ref Initialized);
        if (index == 0) (g.X[0], g.X[1], g.X[2], g.X[3]) = (2, 2, 5, 5);
    }

    [Repair]
    public void CapLast(Counts g, int[] scratch)
    {
        Interlocked.Increment(ref Repairs);
        g.X.CopyTo(scratch);
        if (scratch[3] > 8) g.X[3] = 8;
    }

    [Evaluate]
    public ConstrainedQdResult Evaluate(in Counts g, int[] scratch)
    {
        Interlocked.Increment(ref Calls);
        g.X.CopyTo(scratch);
        int sum = scratch[0] + scratch[1] + scratch[2] + scratch[3];
        float value = scratch[2] * 2f + scratch[3];
        return new(value, scratch[0], scratch[1], sum - 24);
    }

    [Constraint]
    public double MinThird(Counts g) => 2 - g.X[2];
}

/// <summary>3D descriptor grid problem.</summary>
public readonly record struct CubeQdResult(
    [Fitness(Goal.Minimize)] double Error,
    [Descriptor(-5, 5, Bins = 4)] float D0,
    [Descriptor(-5, 5, Bins = 4)] float D1,
    [Descriptor(-5, 5, Bins = 4)] float D2);

[Problem]
public sealed partial class CubeQdProblem
{
    [Evaluate]
    public CubeQdResult Evaluate(Sphere g) => new(g.Value(), g.X[0], g.X[1], g.X[2]);
}

/// <summary>1D descriptor problem with configurable out-of-bounds or NaN descriptors.</summary>
public readonly record struct LineQdResult(
    [Fitness] double Score,
    [Descriptor(0, 1, Bins = 10)] double Feature);

[Problem]
public sealed partial class LineQdProblem
{
    public double FeatureShift;
    public bool ProduceNaN;

    [Evaluate]
    public LineQdResult Evaluate(Sphere g)
    {
        double f = ProduceNaN ? double.NaN : (g.X[0] + 5.0) / 10.0 + FeatureShift;
        return new(100.0 - g.Value(), f);
    }
}

/// <summary>Runtime-sized QD problem.</summary>
[Problem]
public sealed partial class SizedQdProblem(int length)
{
    [Shape] public Ones.Shape Shape() => new(length);

    [Evaluate]
    public LineQdResult Evaluate(Ones g)
    {
        double sum = 0;
        foreach (float v in g.Values) sum += v;
        double mean = sum / g.Values.Length;
        double spread = Math.Abs(g.Values[0] - g.Values[^1]);
        return new(spread, mean);
    }
}

// ---- Allocation regression tests ------------------------------------------------------------

[Collection("AllocationRegression")]
public class MapElitesAllocationTests
{
    [Fact]
    public void Serial_steps_and_queries_do_not_allocate_unconstrained()
    {
        var qd = new MapElites<PlanarArm>(new PlanarArmProblem(), new MapElitesOptions
        {
            BatchSize = 32,
            InitialPopulationSize = 64,
            Seed = 42,
            Parallel = false,
        });
        var probe = PopulationStorage.For<PlanarArm>(1);
        probe.View<PlanarArm>(0).Angles.Fill(0.1);
        Span<int> coords = stackalloc int[2];

        qd.Run(5);

        long before = GC.GetAllocatedBytesForCurrentThread();
        qd.Run(25);
        _ = qd.ComputeQdScore(10.0);
        int cell = qd.FilledCellIndices[0];
        qd.GetCoordinates(cell, coords);
        _ = qd.GetCellIndex(coords);
        _ = qd.LocateCell(qd.GetDescriptors(cell));
        _ = qd.Inject(probe.View<PlanarArm>(0));
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [Fact]
    public void Serial_steps_do_not_allocate_constrained_with_workspace_and_repair()
    {
        var qd = new MapElites<Counts>(new ConstrainedQdProblem(), new MapElitesOptions
        {
            BatchSize = 32,
            InitialPopulationSize = 64,
            Seed = 42,
            Parallel = false,
        });

        qd.Run(5);

        long before = GC.GetAllocatedBytesForCurrentThread();
        qd.Run(25);
        _ = qd.QdScore;
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [Fact]
    public void Serial_steps_do_not_allocate_3d_grid()
    {
        var qd = new MapElites<Sphere>(new CubeQdProblem(), new MapElitesOptions
        {
            BatchSize = 32,
            InitialPopulationSize = 64,
            Seed = 42,
            Parallel = false,
        });

        qd.Run(5);

        long before = GC.GetAllocatedBytesForCurrentThread();
        qd.Run(25);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }
}

// ---- Core unit, determinism, illumination & diagnostics tests -------------------------------

public class MapElitesTests
{
    private static void AssertSameState<TGenome>(MapElites<TGenome> expected, MapElites<TGenome> actual)
        where TGenome : IGenome<TGenome>, allows ref struct
    {
        Assert.Equal(expected.Generation, actual.Generation);
        Assert.Equal(expected.Evaluations, actual.Evaluations);
        Assert.Equal(expected.CellCount, actual.CellCount);
        Assert.Equal(expected.FilledCells, actual.FilledCells);
        Assert.Equal(expected.HasBest, actual.HasBest);
        Assert.Equal(expected.BestCellIndex, actual.BestCellIndex);
        Assert.Equal(expected.BestFitness, actual.BestFitness);
        Assert.Equal(expected.BestViolation, actual.BestViolation);
        Assert.Equal(expected.StagnantGenerations, actual.StagnantGenerations);
        Assert.Equal(expected.ComputeQdScore(10.0), actual.ComputeQdScore(10.0));
        Assert.Equal(expected.FilledCellIndices.ToArray(), actual.FilledCellIndices.ToArray());

        foreach (int cell in expected.FilledCellIndices)
        {
            Assert.True(actual.IsOccupied(cell));
            Assert.Equal(expected.GetFitness(cell), actual.GetFitness(cell));
            Assert.Equal(expected.GetViolation(cell), actual.GetViolation(cell));
            Assert.Equal(expected.GetDescriptors(cell).ToArray(), actual.GetDescriptors(cell).ToArray());
        }
    }

    [Fact]
    public void Parallel_serial_and_stepped_runs_are_bit_identical()
    {
        MapElitesOptions Make(bool parallel) => new()
        {
            BatchSize = 32,
            InitialPopulationSize = 64,
            Seed = 12345,
            Parallel = parallel,
        };

        // 2D unconstrained (PlanarArm)
        var s2 = new MapElites<PlanarArm>(new PlanarArmProblem(), Make(false));
        var p2 = new MapElites<PlanarArm>(new PlanarArmProblem(), Make(true));
        var t2 = new MapElites<PlanarArm>(new PlanarArmProblem(), Make(true));
        s2.Run(30);
        p2.Run(30);
        for (int g = 0; g < 30; g++) t2.Step();
        AssertSameState(s2, p2);
        AssertSameState(s2, t2);
        foreach (int cell in s2.FilledCellIndices)
        {
            Assert.Equal(s2.GetElite(cell).Angles.ToArray(), p2.GetElite(cell).Angles.ToArray());
            Assert.Equal(s2.GetElite(cell).Angles.ToArray(), t2.GetElite(cell).Angles.ToArray());
        }

        // 2D constrained (ConstrainedQdProblem)
        var sc = new MapElites<Counts>(new ConstrainedQdProblem(), Make(false));
        var pc = new MapElites<Counts>(new ConstrainedQdProblem(), Make(true));
        sc.Run(30);
        pc.Run(30);
        AssertSameState(sc, pc);

        // 3D grid (CubeQdProblem)
        var s3 = new MapElites<Sphere>(new CubeQdProblem(), Make(false));
        var p3 = new MapElites<Sphere>(new CubeQdProblem(), Make(true));
        s3.Run(25);
        p3.Run(25);
        AssertSameState(s3, p3);
    }

    [Fact]
    public void Illuminates_planar_robotic_arm_workspace_and_improves_QD_score()
    {
        var qd = new MapElites<PlanarArm>(new PlanarArmProblem(), new MapElitesOptions
        {
            BatchSize = 64,
            InitialPopulationSize = 128,
            Seed = 7,
            Parallel = false,
        });

        Assert.Equal(2, qd.DescriptorCount);
        Assert.Equal(225, qd.CellCount);
        Assert.Equal("TipX", qd.Descriptors[0].Name);
        Assert.Equal("TipY", qd.Descriptors[1].Name);

        int initialFilled = qd.FilledCells;
        double initialQdScore = qd.ComputeQdScore(offset: 10.0);

        qd.Run(250);

        // Reachable unit disk covers pi/4 (~78.5%) of the [-1, 1]^2 bounding box.
        Assert.True(qd.FilledCells > initialFilled);
        Assert.True(qd.Coverage > 0.70, $"Expected arm coverage > 70%, got {qd.Coverage:P1} ({qd.FilledCells}/{qd.CellCount}).");
        Assert.True(qd.ComputeQdScore(offset: 10.0) > initialQdScore);
        Assert.True(qd.BestFitness < 0.02, $"Expected near-zero variance best posture, got {qd.BestFitness}.");

        // Verify median angular variance across the illuminated workspace is low.
        var variances = new double[qd.FilledCells];
        for (int k = 0; k < qd.FilledCells; k++)
            variances[k] = qd.GetFitness(qd.FilledCellIndices[k]);
        Array.Sort(variances);
        double medianVariance = variances[variances.Length / 2];
        Assert.True(medianVariance < 0.25, $"Expected low median angular variance, got {medianVariance:F4}.");
    }

    [Fact]
    public void Constrained_QD_respects_feasibility_repair_initialize_workspace_and_works_in_GA_and_DE()
    {
        var problem = new ConstrainedQdProblem();
        var qd = new MapElites<Counts>(problem, o => o with { InitialPopulationSize = 48, Seed = 5, Parallel = false });

        Assert.Equal(32, qd.BatchSize); // from [Options]
        Assert.Equal(25, qd.CellCount); // 5 x 5
        Assert.Equal(48, problem.Initialized);
        Assert.Equal(48, problem.Repairs);
        Assert.Equal(48, problem.Calls);

        qd.Run(40);

        Assert.Equal(48 + 40 * 32, qd.Evaluations);
        Assert.Equal(48 + 40 * 32, problem.Repairs);
        Assert.Equal(48 + 40 * 32, problem.Calls);
        Assert.True(qd.BestIsFeasible);
        Assert.True(qd.Coverage >= 0.80, $"Expected high coverage on 5x5 grid, got {qd.Coverage:P1}.");

        int feasibleCount = 0;
        var archive = qd.SnapshotArchive();
        Assert.Equal(qd.FilledCells, archive.Length);
        foreach (var sol in archive)
        {
            Assert.True(sol.Genome.X[3] <= 8); // repair held
            if (sol.IsFeasible)
            {
                feasibleCount++;
                Assert.True(sol.Genome.Sum() <= 24);
                Assert.True(sol.Genome.X[2] >= 2);
            }
        }
        Assert.True(feasibleCount >= 20);

        // The exact same problem also implements IProblem<Counts> and runs in GA and DE!
        var ga = new GeneticAlgorithm<Counts>(problem, o => o with { Seed = 1, Parallel = false });
        ga.Run(20);
        Assert.True(ga.BestIsFeasible);

        var de = new DifferentialEvolution<Counts>(problem, new DeOptions { Seed = 1, Parallel = false });
        de.Run(20);
        Assert.True(de.BestIsFeasible);
    }

    [Fact]
    public void Grid_coordinates_bins_override_clamping_discarding_and_fallback_work()
    {
        // Bins override on 3D grid: 2 x 3 x 4 = 24 cells
        var cube = new MapElites<Sphere>(new CubeQdProblem(), new MapElitesOptions
        {
            Bins = [2, 3, 4],
            BatchSize = 16,
            InitialPopulationSize = 16,
            Seed = 3,
            Parallel = false,
        });
        Assert.Equal(24, cube.CellCount);
        Assert.Equal(2, cube.Descriptors[0].Bins);
        Assert.Equal(3, cube.Descriptors[1].Bins);
        Assert.Equal(4, cube.Descriptors[2].Bins);

        Span<int> coords = stackalloc int[3];
        for (int cell = 0; cell < cube.CellCount; cell++)
        {
            cube.GetCoordinates(cell, coords);
            Assert.Equal(cell, cube.GetCellIndex(coords));
        }

        // ClampDescriptors = false discards out-of-range descriptors and falls back cleanly when archive starts empty.
        var shifted = new LineQdProblem { FeatureShift = 5.0 }; // all descriptors in [5, 6], outside [0, 1]
        var discard = new MapElites<Sphere>(shifted, new MapElitesOptions
        {
            ClampDescriptors = false,
            BatchSize = 16,
            InitialPopulationSize = 16,
            Seed = 4,
            Parallel = false,
        });
        Assert.Equal(0, discard.FilledCells);
        Assert.False(discard.HasBest);
        Assert.Equal(-1, discard.BestCellIndex);
        Assert.True(double.IsNaN(discard.BestFitness));
        Assert.Throws<InvalidOperationException>(() => discard.SnapshotBest());
        Assert.Equal(-1, discard.LocateCell([1.5]));
        Assert.Equal(-1, discard.LocateCell([double.NaN]));

        // Step while empty uses FallbackRange without throwing; once shift returns to 0, it illuminates!
        discard.Step();
        Assert.Equal(0, discard.FilledCells);
        shifted.FeatureShift = 0.0;
        discard.Run(10);
        Assert.True(discard.FilledCells >= 5);
        Assert.True(discard.HasBest);

        // ClampDescriptors = true clamps out-of-bounds to 0 or bins-1, but still discards NaN.
        var clamped = new MapElites<Sphere>(new LineQdProblem { FeatureShift = 5.0 }, new MapElitesOptions
        {
            ClampDescriptors = true,
            BatchSize = 16,
            InitialPopulationSize = 16,
            Seed = 4,
            Parallel = false,
        });
        Assert.Equal(1, clamped.FilledCells);
        Assert.True(clamped.IsOccupied([9]));
        Assert.Equal(0, clamped.LocateCell([-100.0]));
        Assert.Equal(9, clamped.LocateCell([100.0]));
        Assert.Equal(-1, clamped.LocateCell([double.NaN]));

        // NaN descriptors are always discarded even when ClampDescriptors = true.
        var nanQd = new MapElites<Sphere>(new LineQdProblem { ProduceNaN = true }, new MapElitesOptions
        {
            ClampDescriptors = true,
            BatchSize = 8,
            InitialPopulationSize = 8,
            Seed = 4,
            Parallel = false,
        });
        Assert.Equal(0, nanQd.FilledCells);
    }

    [Fact]
    public void Runtime_sized_Inject_events_stop_reasons_and_snapshots_work()
    {
        var sized = new MapElites<Ones>(new SizedQdProblem(8), new MapElitesOptions
        {
            BatchSize = 24,
            InitialPopulationSize = 24,
            Seed = 9,
            Parallel = false,
        });
        Assert.Equal(8, sized.Best.Values.Length);

        // Inject exact optimum in cell 5 (feature = 0.5 -> X[0] = 1, X[^1] = 0, others = 0.5 -> spread = 1.0)
        var store = PopulationStorage.For<Ones>(1, sized.Shape);
        var g = store.View<Ones>(0);
        g.Values.Fill(0.5f);
        g.Values[0] = 1.0f;
        g.Values[7] = 0.0f;
        Assert.True(sized.Inject(g));
        Assert.Equal(1.0, sized.BestFitness, 5);
        // Injecting same solution again does not strictly improve -> returns false
        Assert.False(sized.Inject(g));

        sized.Run(30);
        Assert.True(sized.FilledCells >= 6);

        var bestSnap = sized.SnapshotBest();
        Assert.Equal(1.0, bestSnap.Fitness, 5);

        int completed = 0, improved = 0;
        var arm = new MapElites<PlanarArm>(new PlanarArmProblem(), new MapElitesOptions { BatchSize = 16, InitialPopulationSize = 16, Seed = 2, Parallel = false });
        var origBest = arm.SnapshotBest();
        arm.GenerationCompleted += _ => completed++;
        arm.BestImproved += _ => improved++;

        Assert.Equal(StopReason.MaxGenerations, arm.Run(25));
        Assert.Equal(25, completed);
        Assert.True(improved > 0);
        Assert.True(arm.BestFitness < origBest.Fitness);

        Assert.Equal(StopReason.Condition, arm.Run(100, q => q.Generation >= 30));
        Assert.Equal(30, arm.Generation);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Equal(StopReason.Canceled, arm.Run(100, cts.Token));

        var timed = new MapElites<PlanarArm>(new PlanarArmProblem(), new MapElitesOptions
        {
            BatchSize = 16,
            InitialPopulationSize = 16,
            MaxDuration = TimeSpan.FromTicks(1),
            Seed = 2,
            Parallel = false,
        });
        Assert.Equal(StopReason.MaxDuration, timed.Run(10_000));
    }

    private sealed class ZeroDescriptorProblem : IQualityDiversityProblem<Sphere>
    {
        public Goal Goal => Goal.Minimize;
        public int DescriptorCount => 0;
        public ReadOnlySpan<DescriptorAxis> Descriptors => [];
        public void Evaluate(PopulationStorage population, Span<double> scores, int start, int end) { }
        public void Evaluate(PopulationStorage population, Span<double> scores, Span<double> descriptors, Span<double> violations, int start, int end) { }
    }

    [Fact]
    public void Invalid_options_and_arguments_throw()
    {
        var p = new PlanarArmProblem();
        Assert.Throws<ArgumentNullException>(() => new MapElites<PlanarArm>(null!));
        Assert.Throws<ArgumentNullException>(() => new MapElites<PlanarArm>(p, configure: null!));
        Assert.Throws<ArgumentException>(() => new MapElites<PlanarArm>(p, _ => null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MapElites<Sphere>(new ZeroDescriptorProblem()));
        Assert.Throws<ArgumentOutOfRangeException>(() => new DescriptorAxis("x", 5, 5, 10));
        Assert.Throws<ArgumentOutOfRangeException>(() => new DescriptorAxis("x", double.NaN, 5, 10));
        Assert.Throws<ArgumentOutOfRangeException>(() => new DescriptorAxis("x", 0, 5, 0));

        Assert.Throws<ArgumentOutOfRangeException>(() => new MapElites<PlanarArm>(p, new MapElitesOptions { BatchSize = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MapElites<PlanarArm>(p, new MapElitesOptions { InitialPopulationSize = 0 }));
        Assert.Throws<ArgumentException>(() => new MapElites<PlanarArm>(p, new MapElitesOptions { Bins = [10] }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MapElites<PlanarArm>(p, new MapElitesOptions { Bins = [10, 0] }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MapElites<PlanarArm>(p, new MapElitesOptions { CrossoverRate = -0.1f }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MapElites<PlanarArm>(p, new MapElitesOptions { CrossoverRate = 1.1f }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MapElites<PlanarArm>(p, new MapElitesOptions { MaxGenerations = -1 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MapElites<PlanarArm>(p, new MapElitesOptions { MaxDuration = TimeSpan.Zero }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MapElites<PlanarArm>(p, new MapElitesOptions { MaxDegreeOfParallelism = 0 }));

        var qd = new MapElites<PlanarArm>(p, new MapElitesOptions { BatchSize = 8, InitialPopulationSize = 8, Seed = 1, Parallel = false });
        Assert.Throws<ArgumentOutOfRangeException>(() => qd.IsOccupied(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => qd.IsOccupied(qd.CellCount));
        Assert.Throws<ArgumentException>(() => qd.GetCellIndex([0]));
        Assert.Throws<ArgumentOutOfRangeException>(() => qd.GetCellIndex([0, 15]));
        Assert.Throws<ArgumentException>(() => qd.GetCoordinates(0, new int[1]));
        Assert.Throws<ArgumentException>(() => qd.LocateCell([0.0]));
        Assert.Throws<ArgumentOutOfRangeException>(() => qd.ComputeQdScore(double.NaN));

        // Unoccupied cell access throws InvalidOperationException
        int emptyCell = Enumerable.Range(0, qd.CellCount).First(c => !qd.IsOccupied(c));
        Assert.Throws<InvalidOperationException>(() => qd.GetFitness(emptyCell));
        Assert.Throws<InvalidOperationException>(() => qd.SnapshotCell(emptyCell));
    }

    // ---- Source generator & diagnostics tests -----------------------------------------------

    private const string SimpleGenome = "[Genome] public readonly ref partial struct G { [Gene] public partial ref float X { get; } } ";

    [Theory]
    [InlineData("GA052", "public record struct R([Descriptor(0, 1)] double D);", "[Evaluate] public R E(G g) => default;")]
    [InlineData("GA052", "public record struct R([Objective] double A, [Objective] double B, [Descriptor(0, 1)] double D);", "[Evaluate] public R E(G g) => default;")]
    [InlineData("GA052", "public record struct R([Fitness, Descriptor(0, 1)] double A);", "[Evaluate] public R E(G g) => default;")]
    [InlineData("GA052", "public record struct R([Fitness] double F, [Descriptor(0, 1), Constraint] double D);", "[Evaluate] public R E(G g) => default;")]
    [InlineData("GA052", "public record struct R([Fitness] double F, [Descriptor(0, 1)] string D);", "[Evaluate] public R E(G g) => default;")]
    [InlineData("GA052", "public record struct R([Fitness] double F, [Descriptor(1, 1)] double D);", "[Evaluate] public R E(G g) => default;")]
    [InlineData("GA052", "public record struct R([Fitness] double F, [Descriptor(2, 1)] double D);", "[Evaluate] public R E(G g) => default;")]
    [InlineData("GA052", "public record struct R([Fitness] double F, [Descriptor(double.NaN, 1)] double D);", "[Evaluate] public R E(G g) => default;")]
    [InlineData("GA052", "public record struct R([Fitness] double F, [Descriptor(0, 1, Bins = 0)] double D);", "[Evaluate] public R E(G g) => default;")]
    [InlineData("GA052", "public struct R { [Fitness] public double F; [Descriptor(0, 1)] public static double D; }", "[Evaluate] public R E(G g) => default;")]
    [InlineData("GA052", "public struct R { [Fitness] public double F; [Descriptor(0, 1)] private double D; }", "[Evaluate] public R E(G g) => default;")]
    [InlineData("GA052", "public struct R([Descriptor(0, 1)] double d) { [Fitness] public double F => d; }", "[Evaluate] public R E(G g) => default;")]
    [InlineData("GA052", "", "[Fitness] public double F(G g) => 0; [Descriptor(0, 1)] public double Bad => 0;")]
    public void Invalid_descriptor_declarations_report_diagnostics(string id, string types, string members)
    {
        var result = GeneratorTests.Run(SimpleGenome + types + " [Problem] public sealed partial class P { " + members + " }");
        Assert.Equal(id, Assert.Single(result.GeneratorDiagnostics, d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).Id);
        Assert.Empty(result.CompilationErrors);
    }

    [Fact]
    public void Keyword_descriptor_members_and_ref_struct_result_compile_cleanly_without_warnings()
    {
        var result = GeneratorTests.Run("#nullable enable\n" + SimpleGenome + """
            public readonly ref struct R(int f, float d, double c)
            {
                [Fitness(Goal.Minimize)] public int @class { get; } = f;
                [Descriptor(-2.5, 2.5, Bins = 12)] public float @event { get; } = d;
                [Constraint] public double @in { get; } = c;
            }
            [Problem] public sealed partial class P
            {
                [Evaluate] public R E(ref readonly G g) => new(1, g.X, -1);
            }
            """);
        Assert.Empty(result.GeneratorDiagnostics);
        Assert.Empty(result.CompilationErrors);
        Assert.Empty(result.CompilationWarnings);
        string src = result.Sources.Single(s => s.Contains("partial class P"));
        Assert.Contains("IQualityDiversityProblem<", src);
        Assert.Contains("\"event\"", src);
        Assert.Contains("-(double)result.@class", src);
    }
}
