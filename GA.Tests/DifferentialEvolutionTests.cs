namespace GA.Tests;

[Genome]
public readonly ref partial struct ShiftedRosenbrock20
{
    [Gene(Length = 20), Domain(-5, 10)]
    public partial Span<double> X { get; }

    [Fitness(Goal.Minimize)]
    public double Value()
    {
        var x = X;
        double sum = 0;
        for (int i = 0; i < x.Length - 1; i++)
        {
            double xi = x[i] - 0.5;
            double xnext = x[i + 1] - 0.5;
            double a = xnext - xi * xi;
            double b = 1.0 - xi;
            sum += 100.0 * a * a + b * b;
        }
        return sum;
    }
}

[Problem]
public sealed partial class CarProblem
{
    [Fitness]
    public double Score(Car car)
    {
        double s = -car.Drag + car.Seats + car.Engine.Power + car.Engine.Gear + car.Engine.Tune;
        if (car.Engine.Fuel == Fuel.Electric) s += 5;
        foreach (var c in car.Engine.Cylinders) s += c;
        for (int i = 0; i < car.Wheels.Length; i++)
        {
            var w = car.Wheels[i];
            s += w.Pressure[0] + w.Pressure[1] + w.Id;
            if (w.Lugs[0] == 0) s += 1;
        }
        return s;
    }
}

[Collection("AllocationRegression")]
public class DifferentialEvolutionAllocationTests
{
    [Theory]
    [InlineData(DeStrategy.CurrentToPBest1, true)]
    [InlineData(DeStrategy.CurrentToPBest1, false)]
    [InlineData(DeStrategy.Rand1, true)]
    [InlineData(DeStrategy.Best1, true)]
    [InlineData(DeStrategy.CurrentToBest1, true)]
    public void Serial_steps_do_not_allocate_unconstrained(DeStrategy strategy, bool adaptive)
    {
        var de = DifferentialEvolution.Create<Sphere>(new DeOptions
        {
            PopulationSize = 40,
            Strategy = strategy,
            ScaleFactor = adaptive ? null : 0.5f,
            CrossoverRate = adaptive ? null : 0.9f,
            Seed = 42,
            Parallel = false,
        });

        // Warm up JIT and lazy ranking buffers.
        de.Run(5);

        long before = GC.GetAllocatedBytesForCurrentThread();
        de.Run(25);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [Theory]
    [InlineData(DeStrategy.CurrentToPBest1)]
    [InlineData(DeStrategy.Rand1)]
    [InlineData(DeStrategy.Best1)]
    [InlineData(DeStrategy.CurrentToBest1)]
    public void Serial_steps_do_not_allocate_constrained(DeStrategy strategy)
    {
        var de = new DifferentialEvolution<Counts>(new CappedSum(), new DeOptions
        {
            PopulationSize = 40,
            Strategy = strategy,
            Seed = 99,
            Parallel = false,
        });

        de.Run(5);

        long before = GC.GetAllocatedBytesForCurrentThread();
        de.Run(25);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }
}

public class DifferentialEvolutionTests
{
    [Theory]
    [InlineData(0)]     // no archive
    [InlineData(50)]    // far more successes than slots, so most slots are given out twice
    [InlineData(4000)]
    public void Large_population_gives_the_same_result_when_copies_are_shared_between_threads(int archive)
    {
        // 4000 records of 160 bytes are above the size from which accepted trials are copied in parallel.
        var options = new DeOptions { PopulationSize = 4000, ArchiveSize = archive, Seed = 5, Parallel = false };
        var serial = DifferentialEvolution.Create<ShiftedRosenbrock20>(options);
        var parallel = DifferentialEvolution.Create<ShiftedRosenbrock20>(options with { Parallel = true, MaxDegreeOfParallelism = 4 });
        for (int generation = 0; generation < 30; generation++)
        {
            serial.Step();
            parallel.Step();
            Assert.Equal(serial.ArchiveCount, parallel.ArchiveCount);
        }
        Assert.Equal(serial.Scores, parallel.Scores);
        for (int i = 0; i < serial.PopulationSize; i++) Assert.True(serial[i].X.SequenceEqual(parallel[i].X));
    }

    private static void AssertSameState<TGenome>(DifferentialEvolution<TGenome> expected, DifferentialEvolution<TGenome> actual)
        where TGenome : IGenome<TGenome>, allows ref struct
    {
        Assert.Equal(expected.Generation, actual.Generation);
        Assert.Equal(expected.PopulationSize, actual.PopulationSize);
        Assert.Equal(expected.BestIndex, actual.BestIndex);
        Assert.Equal(expected.BestFitness, actual.BestFitness);
        Assert.Equal(expected.BestViolation, actual.BestViolation);
        Assert.Equal(expected.StagnantGenerations, actual.StagnantGenerations);
        Assert.Equal(expected.ArchiveCount, actual.ArchiveCount);
        Assert.Equal(expected.MeanScaleFactor, actual.MeanScaleFactor);
        Assert.Equal(expected.MeanCrossoverRate, actual.MeanCrossoverRate);
        Assert.Equal(expected.Scores.ToArray(), actual.Scores.ToArray());
        Assert.Equal(expected.Violations.ToArray(), actual.Violations.ToArray());
    }

    [Theory]
    [InlineData(DeStrategy.CurrentToPBest1, true, null)]
    [InlineData(DeStrategy.CurrentToPBest1, false, 0)]
    [InlineData(DeStrategy.Rand1, true, null)]
    [InlineData(DeStrategy.Best1, true, null)]
    [InlineData(DeStrategy.CurrentToBest1, true, null)]
    public void Parallel_and_serial_and_single_step_runs_are_bit_identical(DeStrategy strategy, bool adaptive, int? archiveSize)
    {
        DeOptions MakeOptions(bool parallel) => new()
        {
            PopulationSize = 40,
            Strategy = strategy,
            ScaleFactor = adaptive ? null : 0.6f,
            CrossoverRate = adaptive ? null : 0.85f,
            ArchiveSize = archiveSize,
            Seed = 12345,
            Parallel = parallel,
        };

        var serial = DifferentialEvolution.Create<Sphere>(MakeOptions(parallel: false));
        var parallel = DifferentialEvolution.Create<Sphere>(MakeOptions(parallel: true));
        var stepped = DifferentialEvolution.Create<Sphere>(MakeOptions(parallel: true));

        serial.Run(35);
        parallel.Run(35);
        for (int g = 0; g < 35; g++) stepped.Step();

        AssertSameState(serial, parallel);
        AssertSameState(serial, stepped);
        Assert.Equal(serial.SnapshotBest().Genome.X.ToArray(), parallel.SnapshotBest().Genome.X.ToArray());
        Assert.Equal(serial.SnapshotBest().Genome.X.ToArray(), stepped.SnapshotBest().Genome.X.ToArray());

        for (int i = 0; i < serial.PopulationSize; i++)
        {
            Assert.Equal(serial[i].X.ToArray(), parallel[i].X.ToArray());
            Assert.Equal(serial[i].X.ToArray(), stepped[i].X.ToArray());
        }
    }

    [Fact]
    public void Constrained_parallel_and_serial_runs_are_bit_identical()
    {
        var serial = new DifferentialEvolution<Counts>(new CappedSum(), new DeOptions { PopulationSize = 40, Seed = 777, Parallel = false });
        var parallel = new DifferentialEvolution<Counts>(new CappedSum(), new DeOptions { PopulationSize = 40, Seed = 777, Parallel = true });

        serial.Run(40);
        parallel.Run(40);

        AssertSameState(serial, parallel);
        for (int i = 0; i < serial.PopulationSize; i++)
            Assert.Equal(serial[i].X.ToArray(), parallel[i].X.ToArray());
    }

    [Fact]
    public void Solves_non_separable_shifted_Rosenbrock_20D()
    {
        var de = DifferentialEvolution.Create<ShiftedRosenbrock20>(new DeOptions { Seed = 7, Parallel = false });
        Assert.Equal(100, de.PopulationSize);

        de.Run(1000);

        Assert.True(de.BestFitness < 1e-3, $"Expected near-zero Rosenbrock20 fitness, got {de.BestFitness}.");
    }

    [Fact]
    public void Default_population_size_scales_and_clamps_from_problem_defaults()
    {
        var small = new DifferentialEvolution<Counts>(new CappedSum(), new DeOptions { Seed = 1, Parallel = false });
        var medium = DifferentialEvolution.Create<Sphere>(new DeOptions { Seed = 1, Parallel = false });
        var large = DifferentialEvolution.Create<ShiftedRosenbrock20>(new DeOptions { Seed = 1, Parallel = false });

        Assert.Equal(25, small.PopulationSize);   // D=4 -> GA default 50 -> DE default 25
        Assert.Equal(40, medium.PopulationSize);  // D=8 -> GA default 80 -> DE default 40
        Assert.Equal(100, large.PopulationSize);  // D=20 -> GA default 200 -> DE default 100
    }

    [Fact]
    public void Shade_memory_adapts_and_archive_fills_within_capacity()
    {
        var adaptive = DifferentialEvolution.Create<Sphere>(new DeOptions { PopulationSize = 30, ArchiveSize = 20, Seed = 11, Parallel = false });
        Assert.Equal(0.5, adaptive.MeanScaleFactor, 6);
        Assert.Equal(0.5, adaptive.MeanCrossoverRate, 6);
        Assert.Equal(0, adaptive.ArchiveCount);

        adaptive.Run(120);

        Assert.InRange(adaptive.MeanScaleFactor, 0.05, 1.0);
        Assert.InRange(adaptive.MeanCrossoverRate, 0.0, 1.0);
        Assert.NotEqual(0.5, adaptive.MeanScaleFactor);
        Assert.InRange(adaptive.ArchiveCount, 1, 20);
        Assert.True(adaptive.BestFitness < 1e-4, $"Expected Sphere fitness < 1e-4, got {adaptive.BestFitness}.");

        var fixedDe = DifferentialEvolution.Create<Sphere>(new DeOptions
        {
            PopulationSize = 30,
            ScaleFactor = 0.7f,
            CrossoverRate = 0.8f,
            ArchiveSize = 0,
            Seed = 11,
            Parallel = false,
        });
        fixedDe.Run(20);
        Assert.Equal(0.7f, fixedDe.MeanScaleFactor, 6);
        Assert.Equal(0.8f, fixedDe.MeanCrossoverRate, 6);
        Assert.Equal(0, fixedDe.ArchiveCount);
    }

    [Fact]
    public void Constrained_problem_finds_feasible_optimum_and_Impossible_reduces_violation()
    {
        var de = new DifferentialEvolution<Counts>(new CappedSum(), new DeOptions { PopulationSize = 40, Seed = 5, Parallel = false });
        de.Run(80);

        Assert.True(de.BestIsFeasible);
        Assert.Equal(0, de.BestViolation);
        Assert.Equal(10, de.BestFitness);
        Assert.True(de.Best.X[0] >= 3);
        Assert.Equal(10, de.Best.Sum());

        var impossible = new DifferentialEvolution<Counts>(new Impossible(), new DeOptions { PopulationSize = 30, Seed = 5, Parallel = false });
        double initialViolation = impossible.BestViolation;
        impossible.Run(60);
        Assert.False(impossible.BestIsFeasible);
        Assert.True(impossible.BestViolation <= initialViolation);
        Assert.Equal(10, impossible.BestViolation); // max sum is 40, target is 50 -> min violation 10
    }

    [Fact]
    public void Repaired_problem_repairs_initial_and_trial_populations()
    {
        var problem = new RepairedSum();
        var de = new DifferentialEvolution<Counts>(problem, new DeOptions { PopulationSize = 20, Seed = 3, Parallel = false });
        Assert.Equal(20, problem.Repairs);

        de.Run(15);

        Assert.Equal(20 + 15 * 20, problem.Repairs);
        Assert.True(de.Best.Sum() <= 10);
        for (int i = 0; i < de.PopulationSize; i++)
            Assert.True(de[i].Sum() <= 10);
    }

    [Fact]
    public void Works_on_mixed_runtime_sized_nested_variable_length_and_enum_genomes()
    {
        // MixedGenome (real spans, struct spans, ref/value ints & doubles, Gray & non-Gray binary genes)
        var sumProblem = new SumProblem();
        var mixed = new DifferentialEvolution<MixedGenome>(sumProblem, new DeOptions { PopulationSize = 30, Seed = 1, Parallel = false });
        double mixedStart = mixed.BestFitness;
        mixed.Run(40);
        Assert.True(mixed.BestFitness > mixedStart);

        // Runtime-sized self-evaluating genome (Ones)
        var ones = DifferentialEvolution.Create<Ones>(new Ones.Shape(12), o => o with { PopulationSize = 24, Seed = 2, Parallel = false });
        Assert.Equal(12, ones.Best.Values.Length);
        ones.Run(80);
        Assert.True(ones.BestFitness > 11.5, $"Expected Ones(12) near 12, got {ones.BestFitness}.");

        // Runtime-sized complex genome (Delivery: permutation + floats + doubles + variable-length shorts + enums + structs)
        var delivery = new DifferentialEvolution<Delivery>(new DeliveryProblem(6), new DeOptions { PopulationSize = 24, Seed = 3, Parallel = false });
        double deliveryStart = delivery.BestFitness;
        delivery.Run(30);
        Assert.True(delivery.BestFitness <= deliveryStart);
        AssertIsPermutation(delivery.Best.Order);

        // Variable-length Lists (reals, structs, enums, mixed-field structs, [Random] structs, shorts)
        var lists = new DifferentialEvolution<Lists>(new ListsProblem(), new DeOptions { PopulationSize = 20, Seed = 4, Parallel = false });
        lists.Run(20);
        Assert.InRange(lists.Best.Reals.Length, 2, 12);
        Assert.InRange(lists.Best.Rules.Length, 3, 6);

        // EnumGenome (valid enum members only)
        var enums = DifferentialEvolution.Create<EnumGenome>(new DeOptions { PopulationSize = 24, Seed = 5, Parallel = false });
        enums.Run(40);
        Assert.Equal(5, enums.BestFitness);
        Assert.Equal(Direction.West, enums.Best.Heading);
        Assert.Equal(Sparse.@class, enums.Best.Kind);
        Assert.Equal(Single.Only, enums.Best.One);

        // Nested genome + GenomeSpan + permutations (Car)
        var car = new DifferentialEvolution<Car>(new CarProblem(), new DeOptions { PopulationSize = 24, Seed = 6, Parallel = false });
        double carStart = car.BestFitness;
        car.Run(30);
        Assert.True(car.BestFitness >= carStart);
        for (int w = 0; w < car.Best.Wheels.Length; w++)
            AssertIsPermutation(car.Best.Wheels[w].Lugs);
    }

    [Fact]
    public void Inject_and_Replace_repair_evaluate_and_update_best()
    {
        var de = DifferentialEvolution.Create<Sphere>(new DeOptions { PopulationSize = 12, Seed = 10, Parallel = false });
        var storage = PopulationStorage.For<Sphere>(1);
        storage.View<Sphere>(0).X.Clear(); // exact optimum 0

        de.Inject(storage.View<Sphere>(0), count: 3);
        Assert.Equal(0, de.BestFitness);
        Assert.Equal(0, de.GetFitness(de.BestIndex));

        int zeroCount = 0;
        for (int i = 0; i < de.PopulationSize; i++)
            if (de.GetFitness(i) == 0) zeroCount++;
        Assert.True(zeroCount >= 3);

        storage.View<Sphere>(0).X.Fill(2f); // fitness = 8 * 4 = 32
        de.Replace(0, storage.View<Sphere>(0));
        Assert.Equal(32, de.GetFitness(0));

        Assert.Throws<ArgumentOutOfRangeException>(() => de.Inject(storage.View<Sphere>(0), count: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => de.Inject(storage.View<Sphere>(0), count: 13));
        Assert.Throws<ArgumentOutOfRangeException>(() => de.Replace(-1, storage.View<Sphere>(0)));
        Assert.Throws<ArgumentOutOfRangeException>(() => de.Replace(12, storage.View<Sphere>(0)));
    }

    [Fact]
    public void Events_stop_reasons_cancellation_duration_and_snapshot_work()
    {
        var de = DifferentialEvolution.Create<Sphere>(new DeOptions { PopulationSize = 20, Seed = 4, Parallel = false });
        var initialSnap = de.SnapshotBest();
        double initialBest = initialSnap.Fitness;

        int completed = 0;
        int improved = 0;
        de.BestImproved += _ => improved++;
        de.GenerationCompleted += _ => completed++;

        Assert.Equal(StopReason.MaxGenerations, de.Run(25));
        Assert.Equal(25, de.Generation);
        Assert.Equal(25, completed);
        Assert.True(improved > 0);
        Assert.True(de.BestFitness < initialBest);
        Assert.Equal(initialBest, initialSnap.Fitness); // snapshot stays immutable

        // Condition stop
        Assert.Equal(StopReason.Condition, de.Run(100, d => d.Generation >= 30));
        Assert.Equal(30, de.Generation);

        // Cancellation
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Equal(StopReason.Canceled, de.Run(100, cts.Token));
        Assert.Equal(30, de.Generation);

        // MaxDuration
        var timed = DifferentialEvolution.Create<Sphere>(new DeOptions
        {
            PopulationSize = 20,
            MaxDuration = TimeSpan.FromTicks(1),
            Seed = 4,
            Parallel = false,
        });
        Assert.Equal(StopReason.MaxDuration, timed.Run(10_000));
        Assert.True(timed.Elapsed >= TimeSpan.FromTicks(1));
    }

    [Fact]
    public void Invalid_options_and_missing_shape_throw()
    {
        Assert.Throws<ArgumentNullException>(() => new DifferentialEvolution<Sphere>(null!));
        Assert.Throws<ArgumentNullException>(() => DifferentialEvolution.Create<Sphere>(configure: null!));
        Assert.Throws<ArgumentException>(() => DifferentialEvolution.Create<Sphere>(_ => null!));
        Assert.Throws<ArgumentNullException>(() => DifferentialEvolution.Create<Ones>((GenomeShape)null!));
        Assert.Throws<InvalidOperationException>(() => new DifferentialEvolution<Delivery>(new ShapelessDelivery()));

        Assert.Throws<ArgumentOutOfRangeException>(() => DifferentialEvolution.Create<Sphere>(new DeOptions { PopulationSize = 3 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => DifferentialEvolution.Create<Sphere>(new DeOptions { Strategy = (DeStrategy)99 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => DifferentialEvolution.Create<Sphere>(new DeOptions { ScaleFactor = 0f }));
        Assert.Throws<ArgumentOutOfRangeException>(() => DifferentialEvolution.Create<Sphere>(new DeOptions { ScaleFactor = 2.1f }));
        Assert.Throws<ArgumentOutOfRangeException>(() => DifferentialEvolution.Create<Sphere>(new DeOptions { ScaleFactor = float.NaN }));
        Assert.Throws<ArgumentOutOfRangeException>(() => DifferentialEvolution.Create<Sphere>(new DeOptions { CrossoverRate = -0.1f }));
        Assert.Throws<ArgumentOutOfRangeException>(() => DifferentialEvolution.Create<Sphere>(new DeOptions { CrossoverRate = 1.1f }));
        Assert.Throws<ArgumentOutOfRangeException>(() => DifferentialEvolution.Create<Sphere>(new DeOptions { PBestFraction = 0f }));
        Assert.Throws<ArgumentOutOfRangeException>(() => DifferentialEvolution.Create<Sphere>(new DeOptions { PBestFraction = 1.1f }));
        Assert.Throws<ArgumentOutOfRangeException>(() => DifferentialEvolution.Create<Sphere>(new DeOptions { ArchiveSize = -1 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => DifferentialEvolution.Create<Sphere>(new DeOptions { MemorySize = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => DifferentialEvolution.Create<Sphere>(new DeOptions { MaxGenerations = -1 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => DifferentialEvolution.Create<Sphere>(new DeOptions { MaxDuration = TimeSpan.Zero }));
        Assert.Throws<ArgumentOutOfRangeException>(() => DifferentialEvolution.Create<Sphere>(new DeOptions { PopulationSize = 20, MinPopulationSize = 3 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => DifferentialEvolution.Create<Sphere>(new DeOptions { PopulationSize = 20, MinPopulationSize = 21 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => DifferentialEvolution.Create<Sphere>(new DeOptions { PopulationSize = 20, MaxEvaluations = 19 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => DifferentialEvolution.Create<Sphere>(new DeOptions { MaxDegreeOfParallelism = 0 }));
    }

    [Fact]
    public void LShade_population_reduction_is_deterministic_zero_allocation_and_bounds_checked()
    {
        var serial = DifferentialEvolution.Create<Sphere>(new DeOptions
        {
            PopulationSize = 60,
            MinPopulationSize = 10,
            MaxEvaluations = 1_500,
            Seed = 42,
            Parallel = false,
        });
        var parallel = DifferentialEvolution.Create<Sphere>(new DeOptions
        {
            PopulationSize = 60,
            MinPopulationSize = 10,
            MaxEvaluations = 1_500,
            Seed = 42,
            Parallel = true,
        });

        Assert.Equal(60, serial.PopulationSize);
        Assert.Equal(60, serial.Evaluations);

        // Warm up JIT & internal ranking buffer on first step
        serial.Step();
        parallel.Step();

        long before = GC.GetAllocatedBytesForCurrentThread();
        while (serial.Evaluations < 1_800) serial.Step();
        long after = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal(0, after - before);

        while (parallel.Evaluations < 1_800) parallel.Step();

        Assert.Equal(10, serial.PopulationSize);
        Assert.Equal(serial.PopulationSize, parallel.PopulationSize);
        Assert.Equal(serial.Evaluations, parallel.Evaluations);
        Assert.Equal(serial.BestFitness, parallel.BestFitness);
        Assert.Equal(serial.Scores.ToArray(), parallel.Scores.ToArray());
        Assert.Throws<ArgumentOutOfRangeException>(() => serial.GetFitness(10));
        Assert.Throws<ArgumentOutOfRangeException>(() => serial.GetViolation(10));
        Assert.Throws<ArgumentOutOfRangeException>(() => _ = serial[10]);
    }

    [Fact]
    public void DifferentialEvolution_runs_problem_aware_mutation_deterministically_with_zero_allocations()
    {
        var pSerial = new MemeticVecProblem(1.5f);
        var pParallel = new MemeticVecProblem(1.5f);
        var deSerial = new DifferentialEvolution<OpVec>(pSerial, new DeOptions { PopulationSize = 24, Seed = 9, Parallel = false });
        var deParallel = new DifferentialEvolution<OpVec>(pParallel, new DeOptions { PopulationSize = 24, Seed = 9, Parallel = true });

        deSerial.Run(3);
        deParallel.Run(3);

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 10; i++) deSerial.Step();
        long after = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal(0, after - before);

        deParallel.Run(10);
        Assert.True(pSerial.MutationCalls > 0);
        Assert.Equal(deSerial.BestFitness, deParallel.BestFitness);
        Assert.Equal(deSerial.Scores.ToArray(), deParallel.Scores.ToArray());
    }

    [Fact]
    public void RealOperators_DifferentialTrial_respects_bounds_forcedIndex_SIMD_and_extreme_ranges()
    {
        var rng = new Rng(123);

        // Float SIMD path (length 17: 2 AVX2 vectors + 1 scalar tail) with CR = 0 -> exactly 1 mutated coordinate
        float[] targetF = Enumerable.Repeat(1f, 17).ToArray();
        float[] baseF = Enumerable.Repeat(3f, 17).ToArray();
        float[] aF = Enumerable.Repeat(5f, 17).ToArray();
        float[] bF = Enumerable.Repeat(2f, 17).ToArray();
        float[] trialF = new float[17];

        RealOperators.DifferentialTrial<float>(targetF, baseF, aF, bF, trialF, -5f, 5f, scaleFactor: 0.5f, crossoverRate: 0f, currentToBase: false, forcedIndex: 9, ref rng);
        int changed = 0;
        for (int i = 0; i < 17; i++)
        {
            Assert.InRange(trialF[i], -5f, 5f);
            if (trialF[i] != targetF[i])
            {
                changed++;
                Assert.Equal(9, i);
                Assert.Equal(4.5f, trialF[i], 5); // 3 + 0.5 * (5 - 2) = 4.5
            }
        }
        Assert.Equal(1, changed);

        // Boundary midpoint repair: mutant = 3 + 1.0 * (5 - (-5)) = 13 > 5 -> midpoint(target=1, max=5) = 3
        RealOperators.DifferentialTrial<float>(targetF, baseF, aF, Enumerable.Repeat(-5f, 17).ToArray(), trialF, -5f, 5f, scaleFactor: 1f, crossoverRate: 1f, currentToBase: false, forcedIndex: 0, ref rng);
        foreach (float v in trialF)
            Assert.Equal(3f, v, 5);

        // Double SIMD path (length 13) + currentToBase = true + extreme bounds without NaN/Infinity
        double[] targetD = Enumerable.Repeat(-double.MaxValue * 0.5, 13).ToArray();
        double[] baseD = Enumerable.Repeat(double.MaxValue * 0.5, 13).ToArray();
        double[] aD = Enumerable.Repeat(double.MaxValue * 0.75, 13).ToArray();
        double[] bD = Enumerable.Repeat(-double.MaxValue * 0.75, 13).ToArray();
        double[] trialD = new double[13];

        RealOperators.DifferentialTrial<double>(targetD, baseD, aD, bD, trialD, -double.MaxValue, double.MaxValue, scaleFactor: 0.8f, crossoverRate: 1f, currentToBase: true, forcedIndex: 0, ref rng);
        foreach (double v in trialD)
            Assert.True(double.IsFinite(v), $"Expected finite value under extreme bounds, got {v}.");
    }

    [Fact]
    public void IntegerOperators_DifferentialTrial_handles_int_long_and_ulong_bounds()
    {
        var rng = new Rng(456);

        // int with CR = 0 -> exactly 1 mutated coordinate (forcedIndex = 3)
        int[] targetI = [10, 10, 10, 10, 10];
        int[] baseI = [20, 20, 20, 20, 20];
        int[] aI = [30, 30, 30, 30, 30];
        int[] bI = [10, 10, 10, 10, 10];
        int[] trialI = new int[5];

        IntegerOperators.DifferentialTrial<int>(targetI, baseI, aI, bI, trialI, 0, 50, scaleFactor: 0.5f, crossoverRate: 0f, currentToBase: false, forcedIndex: 3, ref rng);
        int changed = 0;
        for (int i = 0; i < 5; i++)
        {
            Assert.InRange(trialI[i], 0, 50);
            if (trialI[i] != 10)
            {
                changed++;
                Assert.Equal(3, i);
                Assert.Equal(30, trialI[i]); // 20 + 0.5 * (30 - 10)
            }
        }
        Assert.Equal(1, changed);

        // Full long range [long.MinValue, long.MaxValue]
        long[] targetL = [long.MinValue / 2, long.MaxValue / 2];
        long[] baseL = [long.MaxValue / 2, long.MinValue / 2];
        long[] aL = [long.MaxValue, long.MinValue];
        long[] bL = [long.MinValue, long.MaxValue];
        long[] trialL = new long[2];
        IntegerOperators.DifferentialTrial<long>(targetL, baseL, aL, bL, trialL, long.MinValue, long.MaxValue, scaleFactor: 0.7f, crossoverRate: 1f, currentToBase: true, forcedIndex: 0, ref rng);
        Assert.InRange(trialL[0], long.MinValue, long.MaxValue);
        Assert.InRange(trialL[1], long.MinValue, long.MaxValue);

        // Full ulong range [0, ulong.MaxValue]
        ulong singleU = IntegerOperators.DifferentialTrialSingle<ulong>(100UL, ulong.MaxValue - 10UL, ulong.MaxValue, 0UL, 0UL, ulong.MaxValue, scaleFactor: 0.5f, crossoverRate: 1f, currentToBase: false, force: true, ref rng);
        Assert.InRange(singleU, 0UL, ulong.MaxValue);
    }

    private static void AssertIsPermutation(ReadOnlySpan<int> p)
    {
        bool[] seen = new bool[p.Length];
        for (int i = 0; i < p.Length; i++)
        {
            Assert.InRange(p[i], 0, p.Length - 1);
            Assert.False(seen[p[i]], $"Duplicate {p[i]} in permutation.");
            seen[p[i]] = true;
        }
    }
}
