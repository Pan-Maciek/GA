namespace GA.Tests;

[Genome]
public readonly ref partial struct TightCorridorArm
{
    [Gene(Length = 6), Domain(-2.5, 2.5)]
    public partial Span<float> Angles { get; }
}

public readonly record struct CorridorResult(
    [Fitness(Goal.Minimize)] double Strain,
    [Descriptor(-1, 1, Bins = 12)] double X,
    [Descriptor(-1, 1, Bins = 12)] double Y,
    [Constraint] double WallHit);

/// <summary>Constrained QD problem where most random poses collide with a barrier, testing FeasiblePriority and Curiosity.</summary>
[Problem]
public sealed partial class TightCorridorProblem
{
    [Evaluate]
    public CorridorResult Evaluate(TightCorridorArm g)
    {
        var a = g.Angles;
        double x = 0, y = 0, heading = 0, strain = 0, viol = 0;
        const double step = 1.0 / 6.0;
        for (int i = 0; i < a.Length; i++)
        {
            heading += a[i];
            strain += a[i] * a[i];
            x += step * Math.Cos(heading);
            y += step * Math.Sin(heading);
            // Vertical barrier at x = 0.25 with a narrow doorway y in [-0.15, 0.15]
            if (Math.Abs(x - 0.25) < 0.12 && Math.Abs(y) > 0.15)
                viol += Math.Abs(y) - 0.15;
        }
        return new(strain / a.Length, x, y, viol);
    }
}

public readonly record struct BiObjResult(
    [Objective(Goal.Minimize)] double A,
    [Objective(Goal.Minimize)] double B);

[Problem]
public sealed partial class BiObjTestProblem
{
    [Evaluate]
    public BiObjResult Evaluate(Sphere g) => new(g.X[0] * g.X[0], (g.X[0] - 2.0) * (g.X[0] - 2.0));
}

public class CoreEngineUpgradeTests
{
    [Theory]
    [InlineData(MapElitesSelection.Uniform, false)]
    [InlineData(MapElitesSelection.FeasiblePriority, false)]
    [InlineData(MapElitesSelection.Curiosity, false)]
    [InlineData(MapElitesSelection.Uniform, true)]
    [InlineData(MapElitesSelection.FeasiblePriority, true)]
    [InlineData(MapElitesSelection.Curiosity, true)]
    public void MapElites_selection_and_line_variation_are_deterministic_parallel_and_serial(
        MapElitesSelection selection, bool useLineVariation)
    {
        var problem = new TightCorridorProblem();
        MapElitesOptions MakeOpts(bool parallel) => new()
        {
            BatchSize = 32,
            InitialPopulationSize = 64,
            Selection = selection,
            LineVariation = useLineVariation ? 0.2f : null,
            CrossoverRate = 0.6f,
            Seed = 77,
            Parallel = parallel,
        };

        var serial = new MapElites<TightCorridorArm>(problem, MakeOpts(parallel: false));
        var parallel = new MapElites<TightCorridorArm>(problem, MakeOpts(parallel: true));

        serial.Run(25);
        parallel.Run(25);

        Assert.Equal(serial.FilledCells, parallel.FilledCells);
        Assert.Equal(serial.FeasibleCells, parallel.FeasibleCells);
        Assert.Equal(serial.BestFitness, parallel.BestFitness);
        Assert.Equal(serial.BestViolation, parallel.BestViolation);
        Assert.Equal(serial.QdScore, parallel.QdScore);
        Assert.Equal(serial.FilledCellIndices.ToArray(), parallel.FilledCellIndices.ToArray());
        Assert.Equal(serial.FeasibleCellIndices.ToArray(), parallel.FeasibleCellIndices.ToArray());
        Assert.Equal(serial.LastUpdatedCells.ToArray(), parallel.LastUpdatedCells.ToArray());
    }

    [Theory]
    [InlineData(MapElitesSelection.FeasiblePriority, false)]
    [InlineData(MapElitesSelection.Curiosity, false)]
    [InlineData(MapElitesSelection.FeasiblePriority, true)]
    [InlineData(MapElitesSelection.Curiosity, true)]
    public void MapElites_upgrades_allocate_nothing_in_steady_state_serial_step(
        MapElitesSelection selection, bool useLineVariation)
    {
        var qd = new MapElites<TightCorridorArm>(new TightCorridorProblem(), new MapElitesOptions
        {
            BatchSize = 32,
            InitialPopulationSize = 64,
            Selection = selection,
            LineVariation = useLineVariation ? 0.2f : null,
            Seed = 12,
            Parallel = false,
        });

        // Warm up JIT and lazy scratch buffers
        qd.Run(5);
        _ = qd.GetStats();

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 10; i++)
        {
            qd.Step();
            _ = qd.LastUpdatedCells.Length;
            _ = qd.GetStats();
        }
        long after = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal(0, after - before);
    }

    [Fact]
    public void MapElites_archive_changed_event_and_feasible_tracking_stay_consistent()
    {
        var qd = new MapElites<TightCorridorArm>(new TightCorridorProblem(), new MapElitesOptions
        {
            BatchSize = 32,
            InitialPopulationSize = 64,
            Selection = MapElitesSelection.FeasiblePriority,
            LineVariation = 0.2f,
            Seed = 5,
            Parallel = false,
        });

        int archiveEvents = 0;
        int totalUpdated = 0;
        qd.ArchiveChanged += engine =>
        {
            archiveEvents++;
            Assert.True(engine.LastUpdatedCells.Length > 0);
            foreach (int cell in engine.LastUpdatedCells) Assert.True(engine.IsOccupied(cell));
            totalUpdated += engine.LastUpdatedCells.Length;
        };

        qd.Run(30);

        Assert.True(archiveEvents > 0);
        Assert.True(totalUpdated > 0);
        int countedFeasible = 0;
        foreach (int cell in qd.FilledCellIndices)
            if (qd.GetViolation(cell) == 0.0) countedFeasible++;
        Assert.Equal(countedFeasible, qd.FeasibleCells);
        Assert.Equal(countedFeasible, qd.FeasibleCellIndices.Length);
        Assert.Equal((double)countedFeasible / qd.CellCount, qd.FeasibleCoverage, precision: 12);
    }

    [Fact]
    public void MapElites_validates_new_option_arguments()
    {
        var p = new PlanarArmProblem();
        Assert.Throws<ArgumentOutOfRangeException>(() => new MapElites<PlanarArm>(p, new MapElitesOptions { Selection = (MapElitesSelection)99 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MapElites<PlanarArm>(p, new MapElitesOptions { FeasibleSelectionProbability = -0.1f }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MapElites<PlanarArm>(p, new MapElitesOptions { FeasibleSelectionProbability = 1.1f }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MapElites<PlanarArm>(p, new MapElitesOptions { LineVariation = 0f }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MapElites<PlanarArm>(p, new MapElitesOptions { LineVariation = 2.5f }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MapElites<PlanarArm>(p, new MapElitesOptions { LineVariation = float.NaN }));
        Assert.Throws<ArgumentException>(() => new MapElites<PlanarArm>(p, new MapElitesOptions { DescriptorBounds = [(0, 1)] }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MapElites<PlanarArm>(p, new MapElitesOptions { DescriptorBounds = [(1, 1), (-1, 1)] }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MapElites<PlanarArm>(p, new MapElitesOptions { DescriptorBounds = [(double.NaN, 1), (-1, 1)] }));
    }

    [Fact]
    public void MapElites_runtime_descriptor_bounds_override_compile_time_axes()
    {
        var qd = new MapElites<PlanarArm>(new PlanarArmProblem(), new MapElitesOptions
        {
            BatchSize = 16,
            InitialPopulationSize = 32,
            Bins = [4, 5],
            DescriptorBounds = [(-0.5, 0.5), (-0.25, 0.75)],
            ClampDescriptors = false,
            Seed = 11,
            Parallel = false,
        });

        Assert.Equal(-0.5, qd.Descriptors[0].Min);
        Assert.Equal(0.5, qd.Descriptors[0].Max);
        Assert.Equal(4, qd.Descriptors[0].Bins);
        Assert.Equal(-0.25, qd.Descriptors[1].Min);
        Assert.Equal(0.75, qd.Descriptors[1].Max);
        Assert.Equal(5, qd.Descriptors[1].Bins);
        Assert.Equal(-1, qd.LocateCell([0.6, 0.0])); // outside overridden max=0.5 with ClampDescriptors=false
        Assert.Equal(0, qd.LocateCell([-0.49, -0.24]));
        qd.Run(5);
        Assert.True(qd.FilledCells > 0);
    }

    [Fact]
    public void All_five_engines_implement_IEvolutionEngine_polymorphically()
    {
        IEvolutionEngine[] engines =
        [
            GeneticAlgorithm.Create<Sphere>(o => o with { PopulationSize = 20, Seed = 1, Parallel = false }),
            DifferentialEvolution.Create<Sphere>(new DeOptions { PopulationSize = 16, Seed = 1, Parallel = false }),
            IslandModel.Create<Sphere>(new IslandOptions { Count = 2, MigrationInterval = 3, Seed = 1, Parallel = false }, o => o with { PopulationSize = 16 }),
            new Nsga2<Sphere>(new BiObjTestProblem(), new Nsga2Options { PopulationSize = 20, Seed = 1, Parallel = false }),
            new MapElites<PlanarArm>(new PlanarArmProblem(), new MapElitesOptions { BatchSize = 16, InitialPopulationSize = 16, Seed = 1, Parallel = false }),
        ];

        foreach (var engine in engines)
        {
            Assert.Equal(0, engine.Generation);
            engine.Step();
            Assert.Equal(1, engine.Generation);
            Assert.Equal(StopReason.MaxGenerations, engine.Run(3));
            Assert.Equal(4, engine.Generation);
            Assert.True(engine.Elapsed > TimeSpan.Zero);
            Assert.InRange(engine.StagnantGenerations, 0, 4);
        }
    }

    [Fact]
    public void PopulationStats_WorstIndex_and_IsBetter_are_accurate_and_zero_allocation()
    {
        var ga = GeneticAlgorithm.Create<Sphere>(o => o with { PopulationSize = 30, Seed = 3, Parallel = false });
        ga.Run(5);

        // Warm up lazy scratch buffer
        var stats = ga.GetStats();
        Assert.Equal(30, stats.Count);
        Assert.Equal(ga.GetFitness(ga.BestIndex), stats.Best, precision: 12);
        Assert.Equal(ga.GetFitness(ga.WorstIndex), stats.Worst, precision: 12);
        Assert.True(stats.Best <= stats.Median && stats.Median <= stats.Worst);
        Assert.True(stats.Best <= stats.Mean && stats.Mean <= stats.Worst);
        Assert.True(stats.StandardDeviation >= 0.0);
        Assert.Equal(ga.BestIndex != ga.WorstIndex, ga.IsBetter(ga.BestIndex, ga.WorstIndex));
        Assert.False(ga.IsBetter(ga.WorstIndex, ga.BestIndex));
        Assert.False(ga.IsBetter(ga.BestIndex, ga.BestIndex));

        var de = DifferentialEvolution.Create<Sphere>(new DeOptions { PopulationSize = 24, Seed = 3, Parallel = false });
        de.Run(5);
        var deStats = de.GetStats();
        Assert.Equal(24, deStats.Count);
        Assert.Equal(de.GetFitness(de.BestIndex), deStats.Best, precision: 12);
        Assert.Equal(de.GetFitness(de.WorstIndex), deStats.Worst, precision: 12);
        Assert.True(de.IsBetter(de.BestIndex, de.WorstIndex));
        Assert.False(de.IsBetter(de.WorstIndex, de.BestIndex));

        var islands = IslandModel.Create<Sphere>(
            new IslandOptions { Count = 3, MigrationInterval = 4, Seed = 3, Parallel = false },
            o => o with { PopulationSize = 16 });
        islands.Run(5);
        var islStats = islands.GetStats();
        Assert.Equal(48, islStats.Count);
        Assert.Equal(islands.BestFitness, islStats.Best, precision: 12);

        // Repeated GetStats / WorstIndex / IsBetter allocate 0 bytes
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 20; i++)
        {
            _ = ga.GetStats();
            _ = ga.WorstIndex;
            _ = ga.IsBetter(ga.BestIndex, ga.WorstIndex);
            _ = de.GetStats();
            _ = de.WorstIndex;
            _ = de.IsBetter(de.BestIndex, de.WorstIndex);
            _ = islands.GetStats();
        }
        long after = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal(0, after - before);
    }

    [Fact]
    public void PopulationStats_and_WorstIndex_respect_Deb_feasibility_rules()
    {
        var qd = new MapElites<TightCorridorArm>(new TightCorridorProblem(), new MapElitesOptions
        {
            BatchSize = 24,
            InitialPopulationSize = 64,
            Selection = MapElitesSelection.FeasiblePriority,
            Seed = 9,
            Parallel = false,
        });
        qd.Run(10);

        var stats = qd.GetStats();
        Assert.Equal(qd.FilledCells, stats.Count);
        Assert.Equal(qd.FeasibleCells, stats.FeasibleCount);
        Assert.Equal((double)qd.FeasibleCells / qd.FilledCells, stats.FeasibleFraction, precision: 12);
        if (stats.FeasibleCount > 0)
        {
            Assert.Equal(0.0, stats.BestViolation);
            Assert.Equal(qd.BestFitness, stats.Best, precision: 12);
        }
    }
}
