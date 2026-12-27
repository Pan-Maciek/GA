namespace GA.Tests;

[Collection("AllocationRegression")]
public class IslandModelAllocationTests
{
    [Theory]
    [InlineData(MigrationTopology.Ring)]
    [InlineData(MigrationTopology.BidirectionalRing)]
    [InlineData(MigrationTopology.Random)]
    [InlineData(MigrationTopology.AllToAll)]
    public void Serial_steps_with_migration_do_not_allocate(MigrationTopology topology)
    {
        var model = new IslandModel<Counts>(
            new CappedSum(),
            new IslandOptions
            {
                Count = 4,
                MigrationInterval = 5,
                MigrantCount = 2,
                Topology = topology,
                Seed = 42,
                Parallel = false,
            },
            o => o with { PopulationSize = 40 });

        // Warm up JIT and lazy buffers.
        model.Run(10);
        model.Migrate();

        long before = GC.GetAllocatedBytesForCurrentThread();
        model.Run(25);
        model.Migrate();
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }
}

public class IslandModelTests
{
    private static void AssertSameState<TGenome>(IslandModel<TGenome> expected, IslandModel<TGenome> actual)
        where TGenome : IGenome<TGenome>, allows ref struct
    {
        Assert.Equal(expected.Generation, actual.Generation);
        Assert.Equal(expected.Migrations, actual.Migrations);
        Assert.Equal(expected.BestFitness, actual.BestFitness);
        Assert.Equal(expected.BestViolation, actual.BestViolation);
        Assert.Equal(expected.BestIslandIndex, actual.BestIslandIndex);
        Assert.Equal(expected.StagnantGenerations, actual.StagnantGenerations);
        Assert.Equal(expected.Islands.Count, actual.Islands.Count);

        for (int i = 0; i < expected.Islands.Count; i++)
        {
            var e = expected.Islands[i];
            var a = actual.Islands[i];
            Assert.Equal(e.Generation, a.Generation);
            Assert.Equal(e.BestFitness, a.BestFitness);
            Assert.Equal(e.BestViolation, a.BestViolation);
            Assert.Equal(e.Scores.ToArray(), a.Scores.ToArray());
            Assert.Equal(e.Violations.ToArray(), a.Violations.ToArray());
        }
    }

    [Theory]
    [InlineData(MigrationTopology.Ring)]
    [InlineData(MigrationTopology.BidirectionalRing)]
    [InlineData(MigrationTopology.Random)]
    [InlineData(MigrationTopology.AllToAll)]
    public void Parallel_and_serial_and_single_step_runs_are_bit_identical(MigrationTopology topology)
    {
        IslandOptions MakeOptions(bool parallel) => new()
        {
            Count = 4,
            MigrationInterval = 10,
            MigrantCount = 2,
            Topology = topology,
            Seed = 12345,
            Parallel = parallel,
        };

        var serial = IslandModel.Create<Sphere>(MakeOptions(parallel: false), o => o with { PopulationSize = 30 });
        var parallel = IslandModel.Create<Sphere>(MakeOptions(parallel: true), o => o with { PopulationSize = 30 });
        var stepped = IslandModel.Create<Sphere>(MakeOptions(parallel: true), o => o with { PopulationSize = 30 });

        serial.Run(35);
        parallel.Run(35);
        for (int g = 0; g < 35; g++) stepped.Step();

        Assert.Equal(3, serial.Migrations);
        AssertSameState(serial, parallel);
        AssertSameState(serial, stepped);

        Assert.Equal(serial.SnapshotBest().Genome.X.ToArray(), parallel.SnapshotBest().Genome.X.ToArray());
        Assert.Equal(serial.SnapshotBest().Genome.X.ToArray(), stepped.SnapshotBest().Genome.X.ToArray());

        for (int i = 0; i < serial.Islands.Count; i++)
        {
            for (int j = 0; j < serial.Islands[i].PopulationSize; j++)
            {
                Assert.Equal(serial.Islands[i][j].X.ToArray(), parallel.Islands[i][j].X.ToArray());
                Assert.Equal(serial.Islands[i][j].X.ToArray(), stepped.Islands[i][j].X.ToArray());
            }
        }
    }

    [Fact]
    public void Islands_receive_distinct_initial_populations()
    {
        var model = IslandModel.Create<Sphere>(
            new IslandOptions { Count = 4, Seed = 99, Parallel = false },
            o => o with { PopulationSize = 20 });

        var firstScores = model.Islands.Select(isl => isl.Scores.ToArray()).ToArray();
        for (int i = 0; i < firstScores.Length; i++)
            for (int j = i + 1; j < firstScores.Length; j++)
                Assert.NotEqual(firstScores[i], firstScores[j]);
    }

    [Fact]
    public void Ring_migration_is_simultaneous_and_does_not_cascade()
    {
        var model = IslandModel.Create<Sphere>(
            new IslandOptions { Count = 4, MigrationInterval = 0, MigrantCount = 1, Topology = MigrationTopology.Ring, Seed = 7, Parallel = false },
            o => o with { PopulationSize = 20 });

        // Plant the exact global optimum (0, 0, ...) on island 0 only.
        var zero = model.Islands[0].SnapshotBest();
        zero.Genome.X.Clear();
        model.Islands[0].Inject(zero.Genome);

        Assert.Equal(0.0, model.Islands[0].BestFitness);
        Assert.True(model.Islands[1].BestFitness > 0.0);
        Assert.True(model.Islands[2].BestFitness > 0.0);
        Assert.True(model.Islands[3].BestFitness > 0.0);

        // Round 1: island 0 -> island 1 only (no same-round cascade to 2 or 3).
        model.Migrate();
        Assert.Equal(1, model.Migrations);
        Assert.Equal(0.0, model.Islands[1].BestFitness);
        Assert.True(model.Islands[2].BestFitness > 0.0);
        Assert.True(model.Islands[3].BestFitness > 0.0);

        // Round 2: island 1 -> island 2, island 3 still untouched.
        model.Migrate();
        Assert.Equal(2, model.Migrations);
        Assert.Equal(0.0, model.Islands[2].BestFitness);
        Assert.True(model.Islands[3].BestFitness > 0.0);

        // Round 3: island 2 -> island 3.
        model.Migrate();
        Assert.Equal(0.0, model.Islands[3].BestFitness);
    }

    [Fact]
    public void Bidirectional_ring_sends_to_both_neighbors_without_cascading()
    {
        var model = IslandModel.Create<Sphere>(
            new IslandOptions { Count = 4, MigrationInterval = 0, MigrantCount = 1, Topology = MigrationTopology.BidirectionalRing, Seed = 11, Parallel = false },
            o => o with { PopulationSize = 20 });

        var zero = model.Islands[0].SnapshotBest();
        zero.Genome.X.Clear();
        model.Islands[0].Inject(zero.Genome);

        model.Migrate();

        // Island 0 sends to both neighbors: 1 and 3, not opposite island 2.
        Assert.Equal(0.0, model.Islands[1].BestFitness);
        Assert.Equal(0.0, model.Islands[3].BestFitness);
        Assert.True(model.Islands[2].BestFitness > 0.0);
    }

    [Fact]
    public void Bidirectional_ring_with_two_islands_exchanges_once_each_way()
    {
        var model = IslandModel.Create<Sphere>(
            new IslandOptions { Count = 2, MigrationInterval = 0, MigrantCount = 3, Topology = MigrationTopology.BidirectionalRing, Seed = 13, Parallel = false },
            o => o with { PopulationSize = 6 });

        var zero = model.Islands[0].SnapshotBest();
        zero.Genome.X.Clear();
        model.Islands[0].Inject(zero.Genome);

        model.Migrate();
        Assert.Equal(0.0, model.Islands[1].BestFitness);
    }

    [Fact]
    public void AllToAll_migration_sends_to_every_other_island_in_one_round()
    {
        var model = IslandModel.Create<Sphere>(
            new IslandOptions { Count = 4, MigrationInterval = 0, MigrantCount = 2, Topology = MigrationTopology.AllToAll, Seed = 17, Parallel = false },
            o => o with { PopulationSize = 20 });

        var zero = model.Islands[0].SnapshotBest();
        zero.Genome.X.Clear();
        model.Islands[0].Inject(zero.Genome);

        model.Migrate();
        for (int i = 0; i < 4; i++)
            Assert.Equal(0.0, model.Islands[i].BestFitness);
    }

    [Fact]
    public void Random_topology_routes_to_a_different_island_each_round()
    {
        var model = IslandModel.Create<Sphere>(
            new IslandOptions { Count = 5, MigrationInterval = 0, MigrantCount = 1, Topology = MigrationTopology.Random, Seed = 23, Parallel = false },
            o => o with { PopulationSize = 20 });

        var zero = model.Islands[0].SnapshotBest();
        zero.Genome.X.Clear();
        model.Islands[0].Inject(zero.Genome);

        model.Migrate();

        // Exactly one island other than 0 should have received the zero genome.
        int recipientsWithZero = Enumerable.Range(1, 4).Count(i => model.Islands[i].BestFitness == 0.0);
        Assert.Equal(1, recipientsWithZero);
    }

    [Fact]
    public void Migration_transfers_distinct_top_migrants_and_replaces_worst()
    {
        var model = IslandModel.Create<Sphere>(
            new IslandOptions { Count = 2, MigrationInterval = 0, MigrantCount = 3, Topology = MigrationTopology.Ring, Seed = 31, Parallel = false },
            o => o with { PopulationSize = 12, EliteCount = 0 });

        var donorTop3 = model.Islands[0].Scores.ToArray().OrderByDescending(s => s).Take(3).ToArray();
        var recipientScoresBefore = model.Islands[1].Scores.ToArray();
        var recipientKept = recipientScoresBefore.OrderByDescending(s => s).Take(9).ToArray();

        model.Migrate();

        var recipientAfter = model.Islands[1].Scores.ToArray().OrderByDescending(s => s).ToArray();
        var expectedAfter = recipientKept.Concat(donorTop3).OrderByDescending(s => s).ToArray();
        Assert.Equal(expectedAfter, recipientAfter);
    }

    [Fact]
    public void Constrained_problem_tracks_feasibility_and_migrates_without_corrupting_violations()
    {
        var model = new IslandModel<Counts>(
            new CappedSum(),
            new IslandOptions { Count = 4, MigrationInterval = 5, MigrantCount = 2, Topology = MigrationTopology.Ring, Seed = 55, Parallel = true },
            o => o with { PopulationSize = 30 });

        model.Run(40);

        Assert.True(model.BestIsFeasible);
        Assert.Equal(0.0, model.BestViolation);
        Assert.Equal(10.0, model.BestFitness);

        // Verify every individual's stored score & violation match CappedSum after migration.
        for (int i = 0; i < model.Islands.Count; i++)
        {
            var isl = model.Islands[i];
            for (int j = 0; j < isl.PopulationSize; j++)
            {
                var g = isl[j];
                int sum = g.Sum();
                double expectedFitness = sum;
                double expectedViolation = Math.Max(0, sum - 10) + Math.Max(0, 3 - g.X[0]);
                Assert.Equal(expectedFitness, isl.GetFitness(j));
                Assert.Equal(expectedViolation, isl.GetViolation(j));
            }
        }
    }

    [Fact]
    public void Heterogeneous_islands_apply_per_island_options_and_sum_population_size()
    {
        int[] popSizes = [20, 30, 40];
        float[] rates = [0.02f, 0.10f, 0.25f];

        var model = IslandModel.Create<Sphere>(
            new IslandOptions { Count = 3, MigrationInterval = 10, MigrantCount = 2, Topology = MigrationTopology.AllToAll, Seed = 77, Parallel = true },
            (i, o) => o with { PopulationSize = popSizes[i], MutationRate = Rate.Fixed(rates[i]) });

        Assert.Equal(90, model.TotalPopulationSize);
        for (int i = 0; i < 3; i++)
        {
            Assert.Equal(popSizes[i], model.Islands[i].PopulationSize);
            Assert.Equal(rates[i], model.Islands[i].Options.MutationRate!.Get(new RateContext(0, 100, 0, 1)));
        }

        double before = model.BestFitness;
        model.Run(40);
        Assert.True(model.BestFitness < before);
        Assert.Equal(4, model.Migrations);
    }

    [Fact]
    public void Runtime_sized_genomes_work_with_factory_and_problem()
    {
        var selfEval = IslandModel.Create<Ones>(
            new Ones.Shape(12),
            new IslandOptions { Count = 3, MigrationInterval = 10, MigrantCount = 1, Seed = 5, Parallel = true },
            o => o with { PopulationSize = 25 });

        double startFitness = selfEval.BestFitness;
        selfEval.Run(30);
        Assert.True(selfEval.BestFitness > startFitness);
        Assert.Equal(12, selfEval.SnapshotBest().Genome.Values.Length);

        var delivery = new IslandModel<Delivery>(
            new DeliveryProblem(8),
            new IslandOptions { Count = 3, MigrationInterval = 10, MigrantCount = 1, Seed = 6, Parallel = true },
            o => o with { PopulationSize = 25 });

        double startCost = delivery.BestFitness;
        delivery.Run(30);
        Assert.True(delivery.BestFitness < startCost);
        Assert.Equal(8, delivery.SnapshotBest().Genome.Order.Length);
    }

    [Fact]
    public void Single_island_and_disabled_migration_work()
    {
        var single = IslandModel.Create<Sphere>(
            new IslandOptions { Count = 1, MigrationInterval = 5, MigrantCount = 1, Seed = 3, Parallel = false },
            o => o with { PopulationSize = 20 });

        single.Run(15);
        single.Migrate();
        Assert.Equal(0, single.Migrations);
        Assert.Equal(0, single.BestIslandIndex);

        var noMigrate = IslandModel.Create<Sphere>(
            new IslandOptions { Count = 3, MigrationInterval = 0, MigrantCount = 1, Seed = 3, Parallel = true },
            o => o with { PopulationSize = 20 });

        noMigrate.Run(15);
        Assert.Equal(0, noMigrate.Migrations);
        noMigrate.Migrate();
        Assert.Equal(1, noMigrate.Migrations);
    }

    [Fact]
    public void Events_stop_conditions_cancellation_and_snapshot_work()
    {
        var model = IslandModel.Create<Sphere>(
            new IslandOptions { Count = 3, MigrationInterval = 5, MigrantCount = 1, Seed = 19, Parallel = true },
            o => o with { PopulationSize = 25 });

        int genEvents = 0, improveEvents = 0, migrateEvents = 0;
        var order = new List<string>();
        model.BestImproved += _ => { improveEvents++; order.Add("improved"); };
        model.MigrationCompleted += _ => { migrateEvents++; order.Add("migrated"); };
        model.GenerationCompleted += _ => { genEvents++; order.Add("gen"); };

        var snapBefore = model.SnapshotBest();
        var reason = model.Run(20, m => m.Generation >= 12);

        Assert.Equal(StopReason.Condition, reason);
        Assert.Equal(12, model.Generation);
        Assert.Equal(12, genEvents);
        Assert.Equal(2, migrateEvents);
        Assert.True(improveEvents > 0);
        Assert.Equal("gen", order[^1]);

        // SnapshotBest survives further evolution without mutating.
        double savedFitness = snapBefore.Fitness;
        float[] savedGenes = snapBefore.Genome.X.ToArray();
        model.Run(20);
        Assert.Equal(savedFitness, snapBefore.Fitness);
        Assert.Equal(savedGenes, snapBefore.Genome.X.ToArray());

        // Pre-canceled token stops immediately.
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Equal(StopReason.Canceled, model.Run(10, cts.Token));
    }

    [Fact]
    public void MaxDuration_stops_run()
    {
        var model = IslandModel.Create<Sphere>(
            new IslandOptions { Count = 2, MaxDuration = TimeSpan.FromMilliseconds(1), Seed = 1, Parallel = false },
            o => o with { PopulationSize = 40 });

        var reason = model.Run(100_000);
        Assert.Equal(StopReason.MaxDuration, reason);
        Assert.True(model.Generation < 100_000);
    }

    [Fact]
    public void Invalid_options_throw()
    {
        Assert.Throws<ArgumentNullException>(() => new IslandModel<Sphere>(null!));
        Assert.Throws<ArgumentNullException>(() => IslandModel.Create<Ones>((GenomeShape)null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => IslandModel.Create<Sphere>(new IslandOptions { Count = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => IslandModel.Create<Sphere>(new IslandOptions { MigrationInterval = -1 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => IslandModel.Create<Sphere>(new IslandOptions { MigrantCount = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => IslandModel.Create<Sphere>(new IslandOptions { Topology = (MigrationTopology)99 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => IslandModel.Create<Sphere>(new IslandOptions { MaxGenerations = -1 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => IslandModel.Create<Sphere>(new IslandOptions { MaxDuration = TimeSpan.Zero }));
        Assert.Throws<ArgumentOutOfRangeException>(() => IslandModel.Create<Sphere>(new IslandOptions { MaxDegreeOfParallelism = 0 }));
        Assert.Throws<ArgumentException>(() => IslandModel.Create<Sphere>(new IslandOptions(), (_, _) => null!));

        // Incoming migrants exceed island population size (AllToAll with 4 islands x 4 migrants = 12 > 10).
        Assert.Throws<ArgumentOutOfRangeException>(() => IslandModel.Create<Sphere>(
            new IslandOptions { Count = 4, MigrantCount = 4, Topology = MigrationTopology.AllToAll },
            o => o with { PopulationSize = 10 }));
    }
}
