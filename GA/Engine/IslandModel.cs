namespace GA;

/// <summary>Factory helpers for <see cref="IslandModel{TGenome}"/> on self-evaluating genomes.</summary>
public static class IslandModel
{
    /// <summary>Creates an island model for a genome that declares its own [Fitness] method.</summary>
    public static IslandModel<TGenome> Create<TGenome>(IslandOptions? options = null, Func<GaOptions, GaOptions>? configureIsland = null)
        where TGenome : ISelfEvaluatingGenome<TGenome>, allows ref struct
        => new(TGenome.DefaultProblem, options, configureIsland);

    /// <summary>Creates an island model for a self-evaluating genome, customising each island's <see cref="GaOptions"/> by island index.</summary>
    public static IslandModel<TGenome> Create<TGenome>(IslandOptions? options, Func<int, GaOptions, GaOptions> configureIsland)
        where TGenome : ISelfEvaluatingGenome<TGenome>, allows ref struct
        => new(TGenome.DefaultProblem, options, configureIsland);

    /// <summary>Creates an island model for a self-evaluating genome with runtime-sized genes.</summary>
    public static IslandModel<TGenome> Create<TGenome>(GenomeShape shape, IslandOptions? options = null, Func<GaOptions, GaOptions>? configureIsland = null)
        where TGenome : ISelfEvaluatingGenome<TGenome>, allows ref struct
    {
        ArgumentNullException.ThrowIfNull(shape);
        return new(TGenome.CreateProblem(shape), options, configureIsland);
    }

    /// <summary>Creates an island model for a self-evaluating runtime-sized genome, customising each island's options by index.</summary>
    public static IslandModel<TGenome> Create<TGenome>(GenomeShape shape, IslandOptions? options, Func<int, GaOptions, GaOptions> configureIsland)
        where TGenome : ISelfEvaluatingGenome<TGenome>, allows ref struct
    {
        ArgumentNullException.ThrowIfNull(shape);
        return new(TGenome.CreateProblem(shape), options, configureIsland);
    }
}

/// <summary>
/// Multi-population island model: runs multiple <see cref="GeneticAlgorithm{TGenome}"/> subpopulations in parallel and
/// periodically exchanges their best individuals according to <see cref="IslandOptions.Topology"/>.
/// </summary>
/// <remarks>
/// Islands run independently between migrations, keeping diversity across separate basins of attraction and avoiding
/// per-generation thread barriers. Seeded runs produce bit-identical results sequentially and in parallel, and a
/// steady-state serial generation (including migration) allocates nothing.
/// </remarks>
public sealed class IslandModel<TGenome> : IEvolutionEngine, IEngineLoop
    where TGenome : IGenome<TGenome>, allows ref struct
{
    private const ulong MigrationStream = ulong.MaxValue - 1;

    private readonly IProblem<TGenome> _problem;
    private readonly GenomeShape? _shape;
    private readonly GeneticAlgorithm<TGenome>[] _islands;
    private readonly bool _minimize;
    private readonly ulong _seed;
    private readonly int _defaultMaxGenerations;
    private readonly ParallelChunkRunner? _runner;
    private readonly Action<int, int> _stepRange;
    private int _epochSteps;

    private readonly PopulationStorage _bestStore;
    private readonly PopulationStorage _migrantBuffer;
    private readonly double[] _migrantScores;
    private readonly double[] _migrantViolations;
    private readonly int[] _targets;       // donor -> recipient permutation for Random topology
    private readonly int[] _incomingSlots; // scratch slot list for one recipient during MigrateCore

    private int _bestIslandIndex;
    private double _bestScore;
    private double _bestViolation;
    private bool _hasBest;
    private int _bestGeneration;
    private long _elapsedTicks;
    private double[]? _statsScores;
    private double[]? _statsViolations;
    private double[]? _statsScratch;

    /// <summary>Creates an island model where every island shares the same base options (each receiving a distinct derived seed).</summary>
    public IslandModel(IProblem<TGenome> problem, IslandOptions? options = null, Func<GaOptions, GaOptions>? configureIsland = null)
        : this(problem, options, configureIsland is null ? null : (_, o) => configureIsland(o))
    {
    }

    /// <summary>
    /// Creates an island model with per-island <see cref="GaOptions"/> customisation (e.g. heterogeneous mutation rates or
    /// selection pressures across islands).
    /// </summary>
    public IslandModel(IProblem<TGenome> problem, IslandOptions? options, Func<int, GaOptions, GaOptions>? configureIsland)
    {
        ArgumentNullException.ThrowIfNull(problem);
        Options = options ?? new IslandOptions();
        ArgumentOutOfRangeException.ThrowIfLessThan(Options.Count, 1, nameof(IslandOptions.Count));
        ArgumentOutOfRangeException.ThrowIfNegative(Options.MigrationInterval, nameof(IslandOptions.MigrationInterval));
        ArgumentOutOfRangeException.ThrowIfLessThan(Options.MigrantCount, 1, nameof(IslandOptions.MigrantCount));
        if (Options.Topology is not (MigrationTopology.Ring or MigrationTopology.BidirectionalRing or MigrationTopology.Random or MigrationTopology.AllToAll))
            throw new ArgumentOutOfRangeException(nameof(IslandOptions.Topology), Options.Topology, "Unknown migration topology.");
        if (Options.MaxGenerations is int maxGens)
            ArgumentOutOfRangeException.ThrowIfNegative(maxGens, nameof(IslandOptions.MaxGenerations));
        if (Options.MaxDuration is TimeSpan maxDuration)
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(maxDuration, TimeSpan.Zero, nameof(IslandOptions.MaxDuration));
        if (Options.MaxDegreeOfParallelism is int maxDegree)
            ArgumentOutOfRangeException.ThrowIfLessThan(maxDegree, 1, nameof(IslandOptions.MaxDegreeOfParallelism));

        _problem = problem;
        _minimize = problem.Goal == Goal.Minimize;
        _seed = Options.Seed ?? (ulong)Random.Shared.NextInt64();

        var baseOptions = problem.CreateOptions()
            ?? throw new InvalidOperationException("CreateOptions returned null.");
        _defaultMaxGenerations = Options.MaxGenerations ?? baseOptions.MaxGenerations;

        int count = Options.Count;
        int incomingLinks = IncomingLinksPerIsland(count, Options.Topology);
        int incomingCount = incomingLinks * Options.MigrantCount;

        // Build and validate per-island options on the caller thread before parallel construction.
        var islandOptions = new GaOptions[count];
        int totalPop = 0;
        for (int i = 0; i < count; i++)
        {
            ulong islandSeed = Rng.StreamKey(_seed, (ulong)i + 1);
            GaOptions seeded = count == 1
                ? baseOptions with { Seed = islandSeed, Parallel = Options.Parallel, MaxDegreeOfParallelism = Options.MaxDegreeOfParallelism }
                : baseOptions with { Seed = islandSeed, Parallel = false };
            GaOptions configured = configureIsland is null
                ? seeded
                : configureIsland(i, seeded) ?? throw new ArgumentException("The configureIsland delegate returned null.", nameof(configureIsland));
            if (count > 1 && Options.MigrantCount > configured.PopulationSize)
                throw new ArgumentOutOfRangeException(nameof(IslandOptions.MigrantCount), Options.MigrantCount,
                    $"Island {i} has PopulationSize {configured.PopulationSize}, which is smaller than MigrantCount ({Options.MigrantCount}).");
            if (count > 1 && incomingCount > configured.PopulationSize)
                throw new ArgumentOutOfRangeException(nameof(IslandOptions.MigrantCount), Options.MigrantCount,
                    $"Island {i} receives {incomingCount} migrants per round ({Options.Topology}, {count} islands x {Options.MigrantCount}), exceeding its PopulationSize ({configured.PopulationSize}).");
            islandOptions[i] = configured;
            totalPop = checked(totalPop + configured.PopulationSize);
        }
        TotalPopulationSize = totalPop;

        _runner = EngineHelpers.CreateRunner(Options.Parallel, Options.MaxDegreeOfParallelism, count);

        _islands = new GeneticAlgorithm<TGenome>[count];
        long start = Stopwatch.GetTimestamp();
        if (_runner is not null)
        {
            _runner.Run(0, count, chunkSize: 1, (s, e) =>
            {
                for (int i = s; i < e; i++)
                {
                    try { _islands[i] = new GeneticAlgorithm<TGenome>(problem, islandOptions[i]); }
                    catch (EvaluationException ex) { throw ex.WithIsland(i, _seed); }
                }
            });
        }
        else
        {
            for (int i = 0; i < count; i++)
            {
                try { _islands[i] = new GeneticAlgorithm<TGenome>(problem, islandOptions[i]); }
                catch (EvaluationException ex) { throw ex.WithIsland(i, _seed); }
            }
        }

        _shape = _islands[0].Shape;
        _bestStore = PopulationStorage.For<TGenome>(1, _shape);
        int bufferSlots = count > 1 ? checked(count * Options.MigrantCount) : 0;
        _migrantBuffer = PopulationStorage.For<TGenome>(bufferSlots, _shape);
        _migrantScores = bufferSlots > 0 ? new double[bufferSlots] : [];
        _migrantViolations = bufferSlots > 0 ? new double[bufferSlots] : [];
        _targets = count > 1 && Options.Topology == MigrationTopology.Random ? new int[count] : [];
        _incomingSlots = incomingCount > 0 ? new int[incomingCount] : [];
        _stepRange = StepIslandsRange;

        SyncBestFromIslands();
        _elapsedTicks = Stopwatch.GetElapsedTime(start).Ticks;
    }

    public IslandOptions Options { get; }
    public IProblem<TGenome> Problem => _problem;
    public GenomeShape? Shape => _shape;

    /// <summary>The underlying islands.</summary>
    public IReadOnlyList<GeneticAlgorithm<TGenome>> Islands => _islands;

    /// <summary>Sum of <see cref="GeneticAlgorithm{TGenome}.PopulationSize"/> across all islands.</summary>
    public int TotalPopulationSize { get; }

    /// <summary>Generations completed on every island.</summary>
    public int Generation { get; private set; }

    /// <summary>Number of migration rounds performed so far.</summary>
    public int Migrations { get; private set; }

    /// <summary>Wall-clock time spent constructing islands, stepping generations, and migrating. Excludes event handler time.</summary>
    public TimeSpan Elapsed => TimeSpan.FromTicks(_elapsedTicks);

    /// <summary>Generations since global <see cref="Best"/> last improved.</summary>
    public int StagnantGenerations => Generation - _bestGeneration;

    /// <summary>Index of the island that produced the current global <see cref="Best"/>.</summary>
    public int BestIslandIndex => _bestIslandIndex;

    /// <summary>Fitness of the best individual ever seen across all islands, as returned by the [Fitness] method.</summary>
    public double BestFitness => _minimize ? -_bestScore : _bestScore;

    /// <summary>Total constraint violation of <see cref="Best"/>; 0 when feasible (or unconstrained).</summary>
    public double BestViolation => _bestViolation;

    /// <summary>Whether <see cref="Best"/> satisfies every constraint.</summary>
    public bool BestIsFeasible => _bestViolation == 0;

    /// <summary>Live view of the best individual ever seen across all islands.</summary>
    public TGenome Best => _bestStore.View<TGenome>(0);

    /// <summary>Summary fitness and feasibility statistics aggregated across all islands in the current generation.</summary>
    public PopulationStats GetStats()
    {
        bool constrained = _problem.HasConstraints;
        int total = TotalPopulationSize;
        if (_statsScores is null || _statsScores.Length < total)
            _statsScores = new double[total];
        if (constrained && (_statsViolations is null || _statsViolations.Length < total))
            _statsViolations = new double[total];

        int offset = 0;
        for (int i = 0; i < _islands.Length; i++)
        {
            var isl = _islands[i];
            int n = isl.PopulationSize;
            isl.Scores.CopyTo(_statsScores.AsSpan(offset, n));
            if (constrained) isl.Violations.CopyTo(_statsViolations!.AsSpan(offset, n));
            offset += n;
        }
        return PopulationStatsCalculator.Compute(
            _statsScores.AsSpan(0, total),
            constrained ? _statsViolations.AsSpan(0, total) : default,
            _minimize, constrained, ref _statsScratch);
    }

    /// <summary>Raised on the caller thread after each generation of <see cref="Step"/> or single-stepped <c>Run</c>.</summary>
    public event Action<IslandModel<TGenome>>? GenerationCompleted;

    /// <summary>Raised on the caller thread after a generation that strictly improved global <see cref="Best"/>.</summary>
    public event Action<IslandModel<TGenome>>? BestImproved;

    /// <summary>Raised on the caller thread after each migration round.</summary>
    public event Action<IslandModel<TGenome>>? MigrationCompleted;

    /// <summary>Copies global <see cref="Best"/> into an immutable <see cref="Solution{TGenome}"/>. Allocates.</summary>
    public Solution<TGenome> SnapshotBest()
        => new(_bestStore.CopyRecordBytes(0), _shape, BestFitness, _bestViolation);

    /// <summary>Advances every island by one generation and triggers migration when due.</summary>
    public void Step()
    {
        long start = Stopwatch.GetTimestamp();
        StepIslands(1);
        Generation++;
        bool improved = SyncBestFromIslands();
        bool migrated = false;
        if (Options.MigrationInterval > 0 && Generation % Options.MigrationInterval == 0 && _islands.Length > 1)
        {
            MigrateCore();
            migrated = true;
        }
        _elapsedTicks += Stopwatch.GetElapsedTime(start).Ticks;

        if (improved) BestImproved?.Invoke(this);
        if (migrated) MigrationCompleted?.Invoke(this);
        GenerationCompleted?.Invoke(this);
    }

    /// <summary>Performs one migration round immediately across all islands. No-op when there is only one island.</summary>
    public void Migrate()
    {
        if (_islands.Length <= 1) return;
        long start = Stopwatch.GetTimestamp();
        MigrateCore();
        _elapsedTicks += Stopwatch.GetElapsedTime(start).Ticks;
        MigrationCompleted?.Invoke(this);
    }

    /// <summary>Runs the default generation budget; see <see cref="Run(int, CancellationToken)"/>.</summary>
    public StopReason Run(CancellationToken cancellationToken = default) => Run(_defaultMaxGenerations, cancellationToken);

    /// <summary>Runs until <paramref name="stop"/> returns true or the default generation budget is reached.</summary>
    public StopReason Run(Func<IslandModel<TGenome>, bool> stop, CancellationToken cancellationToken = default)
        => Run(_defaultMaxGenerations, stop, cancellationToken);

    /// <summary>Runs up to <paramref name="generations"/> generations, stopping early on <see cref="IslandOptions.MaxDuration"/> or cancellation.</summary>
    public StopReason Run(int generations, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(generations);
        return RunCore(generations, null, cancellationToken);
    }

    /// <summary>Runs until <paramref name="stop"/> returns true, <paramref name="maxGenerations"/> is reached, <see cref="IslandOptions.MaxDuration"/> expires, or cancellation is requested.</summary>
    public StopReason Run(int maxGenerations, Func<IslandModel<TGenome>, bool> stop, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxGenerations);
        ArgumentNullException.ThrowIfNull(stop);
        return RunCore(maxGenerations, stop, cancellationToken);
    }

    private StopReason RunCore(int generations, Func<IslandModel<TGenome>, bool>? stop, CancellationToken cancellationToken)
    {
        // Fast path: when nothing needs per-generation inspection, run entire inter-migration epochs in one parallel dispatch.
        bool canBatchEpochs = _runner is not null
            && stop is null
            && GenerationCompleted is null
            && BestImproved is null
            && Options.MaxDuration is null
            && !cancellationToken.CanBeCanceled;

        if (canBatchEpochs)
        {
            int remaining = generations;
            int interval = Options.MigrationInterval;
            while (remaining > 0)
            {
                int batch = interval > 0
                    ? Math.Min(remaining, interval - (Generation % interval))
                    : remaining;
                long start = Stopwatch.GetTimestamp();
                StepIslands(batch);
                Generation += batch;
                remaining -= batch;
                SyncBestFromIslands();
                bool migrated = false;
                if (interval > 0 && Generation % interval == 0 && _islands.Length > 1)
                {
                    MigrateCore();
                    migrated = true;
                }
                _elapsedTicks += Stopwatch.GetElapsedTime(start).Ticks;
                if (migrated) MigrationCompleted?.Invoke(this);
            }
            return StopReason.MaxGenerations;
        }

        return EngineHelpers.Run(this, generations, stop, cancellationToken);
    }

    TimeSpan? IEngineLoop.MaxDuration => Options.MaxDuration;
    long IEngineLoop.ElapsedTicks => _elapsedTicks;

    private void StepIslands(int steps)
    {
        if (_runner is null)
        {
            for (int i = 0; i < _islands.Length; i++)
            {
                var island = _islands[i];
                try
                {
                    for (int s = 0; s < steps; s++) island.Step();
                }
                catch (EvaluationException ex)
                {
                    throw ex.WithIsland(i, _seed);
                }
            }
            return;
        }
        _epochSteps = steps;
        _runner.Run(0, _islands.Length, chunkSize: 1, _stepRange);
    }

    private void StepIslandsRange(int start, int end)
    {
        int steps = _epochSteps;
        for (int i = start; i < end; i++)
        {
            var island = _islands[i];
            try
            {
                for (int s = 0; s < steps; s++) island.Step();
            }
            catch (EvaluationException ex)
            {
                throw ex.WithIsland(i, _seed);
            }
        }
    }

    /// <summary>
    /// Simultaneous migration: snapshots every island's top migrants into <see cref="_migrantBuffer"/> before injecting into
    /// any recipient, so migrants never cascade across multiple hops in a single round.
    /// </summary>
    private void MigrateCore()
    {
        int count = _islands.Length;
        int m = Options.MigrantCount;

        // Phase 1: snapshot migrants from every island before mutating any recipient.
        for (int i = 0; i < count; i++)
            _islands[i].ExportTop(_migrantBuffer, i * m, _migrantScores, _migrantViolations, m);

        // Phase 2: route and inject into each recipient's worst slots.
        switch (Options.Topology)
        {
            case MigrationTopology.Ring:
                for (int recipient = 0; recipient < count; recipient++)
                {
                    int donor = recipient == 0 ? count - 1 : recipient - 1;
                    FillSlots(donor * m, m, 0);
                    _islands[recipient].ImportMigrants(_migrantBuffer, _incomingSlots, _migrantScores, _migrantViolations);
                }
                break;

            case MigrationTopology.BidirectionalRing:
                for (int recipient = 0; recipient < count; recipient++)
                {
                    int prev = recipient == 0 ? count - 1 : recipient - 1;
                    FillSlots(prev * m, m, 0);
                    if (count > 2)
                    {
                        int next = recipient + 1 == count ? 0 : recipient + 1;
                        FillSlots(next * m, m, m);
                    }
                    _islands[recipient].ImportMigrants(_migrantBuffer, _incomingSlots, _migrantScores, _migrantViolations);
                }
                break;

            case MigrationTopology.Random:
            {
                // Sattolo's algorithm: uniform random single cycle (no self-migration, every island sends & receives once).
                var rng = new Rng(_seed, MigrationStream, (ulong)Migrations);
                for (int i = 0; i < count; i++) _targets[i] = i;
                for (int i = count - 1; i > 0; i--)
                {
                    int j = rng.NextInt(i);
                    (_targets[i], _targets[j]) = (_targets[j], _targets[i]);
                }
                for (int donor = 0; donor < count; donor++)
                {
                    int recipient = _targets[donor];
                    FillSlots(donor * m, m, 0);
                    _islands[recipient].ImportMigrants(_migrantBuffer, _incomingSlots, _migrantScores, _migrantViolations);
                }
                break;
            }

            case MigrationTopology.AllToAll:
                for (int recipient = 0; recipient < count; recipient++)
                {
                    int pos = 0;
                    for (int donor = 0; donor < count; donor++)
                    {
                        if (donor == recipient) continue;
                        FillSlots(donor * m, m, pos);
                        pos += m;
                    }
                    _islands[recipient].ImportMigrants(_migrantBuffer, _incomingSlots, _migrantScores, _migrantViolations);
                }
                break;
        }

        Migrations++;
    }

    private void FillSlots(int sourceStart, int count, int destStart)
    {
        for (int k = 0; k < count; k++)
            _incomingSlots[destStart + k] = sourceStart + k;
    }

    private bool SyncBestFromIslands()
    {
        int bestIdx = -1;
        double bestScore = _bestScore;
        double bestViolation = _bestViolation;
        int bestGen = _bestGeneration;
        bool hasBest = _hasBest;

        for (int i = 0; i < _islands.Length; i++)
        {
            var island = _islands[i];
            double s = island.BestCanonicalScore;
            double v = island.BestViolation;
            int g = island.BestGeneration;
            if (!hasBest || SelectionMath.IsBetterPair(s, v, bestScore, bestViolation))
            {
                bestIdx = i;
                bestScore = s;
                bestViolation = v;
                bestGen = g;
                hasBest = true;
            }
            else if (bestIdx >= 0 && v == bestViolation && s == bestScore && g < bestGen)
            {
                // When batching epochs, break ties toward the island that reached the new best earliest.
                bestIdx = i;
                bestGen = g;
            }
        }

        if (bestIdx < 0) return false;
        _islands[bestIdx].CopyBestTo(_bestStore, 0);
        (_bestIslandIndex, _bestScore, _bestViolation, _bestGeneration, _hasBest) = (bestIdx, bestScore, bestViolation, bestGen, true);
        return true;
    }

    private static int IncomingLinksPerIsland(int count, MigrationTopology topology) => count <= 1 ? 0 : topology switch
    {
        MigrationTopology.Ring or MigrationTopology.Random => 1,
        MigrationTopology.BidirectionalRing => count == 2 ? 1 : 2,
        MigrationTopology.AllToAll => count - 1,
        _ => 0,
    };
}
