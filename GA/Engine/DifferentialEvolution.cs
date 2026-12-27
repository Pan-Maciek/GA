namespace GA;

/// <summary>Factory helpers for <see cref="DifferentialEvolution{TGenome}"/> on self-evaluating genomes.</summary>
public static class DifferentialEvolution
{
    /// <summary>Creates a Differential Evolution engine for a genome that declares its own [Fitness] method.</summary>
    public static DifferentialEvolution<TGenome> Create<TGenome>(DeOptions? options = null)
        where TGenome : ISelfEvaluatingGenome<TGenome>, allows ref struct
        => new(TGenome.DefaultProblem, options);

    /// <summary>Creates a Differential Evolution engine for a self-evaluating genome, adjusting the default options.</summary>
    public static DifferentialEvolution<TGenome> Create<TGenome>(Func<DeOptions, DeOptions> configure)
        where TGenome : ISelfEvaluatingGenome<TGenome>, allows ref struct
        => new(TGenome.DefaultProblem, configure);

    /// <summary>Creates a Differential Evolution engine for a self-evaluating genome with runtime-sized genes.</summary>
    public static DifferentialEvolution<TGenome> Create<TGenome>(GenomeShape shape, DeOptions? options = null)
        where TGenome : ISelfEvaluatingGenome<TGenome>, allows ref struct
    {
        ArgumentNullException.ThrowIfNull(shape);
        return new(TGenome.CreateProblem(shape), options);
    }

    /// <summary>Creates a Differential Evolution engine for a self-evaluating runtime-sized genome, adjusting the default options.</summary>
    public static DifferentialEvolution<TGenome> Create<TGenome>(GenomeShape shape, Func<DeOptions, DeOptions> configure)
        where TGenome : ISelfEvaluatingGenome<TGenome>, allows ref struct
    {
        ArgumentNullException.ThrowIfNull(shape);
        return new(TGenome.CreateProblem(shape), configure);
    }
}

/// <summary>
/// Differential Evolution engine with SHADE success-history parameter adaptation (<c>DE/current-to-pbest/1/bin</c> by
/// default) and classic <c>DE/rand/1</c>, <c>DE/best/1</c> and <c>DE/current-to-best/1</c> strategies.
/// </summary>
/// <remarks>
/// Difference-vector perturbation automatically aligns with correlated valleys and non-separable landscapes where
/// coordinate-aligned crossovers stall, and 1-to-1 greedy selection preserves diversity without premature collapse.
/// Seeded runs are bit-identical sequentially and in parallel, and a steady-state serial generation allocates nothing.
/// </remarks>
public sealed class DifferentialEvolution<TGenome> : IEvolutionEngine, IEngineLoop
    where TGenome : IGenome<TGenome>, allows ref struct
{
    private readonly IProblem<TGenome> _problem;
    private readonly GenomeShape? _shape;
    private readonly bool _minimize;
    private readonly bool _constrained;
    private readonly ulong _seed;
    private readonly int _defaultMaxGenerations;
    private readonly bool _adaptiveF;
    private readonly bool _adaptiveCr;
    private readonly float _fixedF;
    private readonly float _fixedCr;
    private readonly ParallelChunkRunner? _runner;
    private readonly Action<int, int> _initRange;
    private readonly Action<int, int> _trialRange;

    private PopulationStorage _current;
    private PopulationStorage _trial;
    private readonly PopulationStorage? _archive;
    private readonly int _initialPopulationSize;
    private readonly int _minPopulationSize;
    private readonly long _lshadeBudget;
    private readonly int _initialArchiveCapacity;
    private int _archiveCapacity;
    private int _archiveCount;

    private double[] _scores;
    private double[] _trialScores;
    private double[] _violations;
    private double[] _trialViolations;
    private readonly float[] _trialF;
    private readonly float[] _trialCr;
    private readonly double[] _memoryF;
    private readonly double[] _memoryCr;
    private readonly double[] _successF;
    private readonly double[] _successCr;
    private readonly double[] _successDelta;
    private readonly byte[] _successKind; // 0 = feasible fitness gain, 1 = constraint violation reduction
    private int _memoryIndex;

    // Copying the accepted trials of a large population is shared between the threads; see SelectAndAdapt.
    private const int ParallelCopyBytes = 256 * 1024;
    private readonly int[] _copyPlan = [];     // per individual: an archive slot, AcceptOnly or Reject
    private readonly int[] _slotSource = [];   // per archive slot: the last individual that was given it
    private readonly Action<int, int> _copyRange;
    private double _ticksPerCopy;
    private const int AcceptOnly = -1, Reject = -2;

    private readonly PopulationRanking _ranking;
    private int[] _ranked = [];

    private readonly PopulationStorage _bestStore;
    private int _bestIndex;
    private double _bestScore;
    private double _bestViolation;
    private bool _hasBest;
    private int _bestGeneration;
    private long _elapsedTicks;
    private double _ticksPerIndividual;
    private double[]? _statsScratch;

    /// <summary>Creates a Differential Evolution engine, adjusting default <see cref="DeOptions"/>.</summary>
    public DifferentialEvolution(IProblem<TGenome> problem, Func<DeOptions, DeOptions> configure)
        : this(problem, Configure(problem, configure))
    {
    }

    private static DeOptions Configure(IProblem<TGenome> problem, Func<DeOptions, DeOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(problem);
        ArgumentNullException.ThrowIfNull(configure);
        return configure(new DeOptions())
            ?? throw new ArgumentException("The configure delegate returned null.", nameof(configure));
    }

    /// <summary>Creates a Differential Evolution engine for <paramref name="problem"/>.</summary>
    public DifferentialEvolution(IProblem<TGenome> problem, DeOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(problem);
        Options = options ?? new DeOptions();

        if (Options.Strategy is not (DeStrategy.CurrentToPBest1 or DeStrategy.Rand1 or DeStrategy.Best1 or DeStrategy.CurrentToBest1))
            throw new ArgumentOutOfRangeException(nameof(DeOptions.Strategy), Options.Strategy, "Unknown Differential Evolution strategy.");
        if (Options.ScaleFactor is float sf && !(sf > 0f && sf <= 2f))
            throw new ArgumentOutOfRangeException(nameof(DeOptions.ScaleFactor), sf, "Must be in (0, 2].");
        if (Options.CrossoverRate is float cr && !(cr >= 0f && cr <= 1f))
            throw new ArgumentOutOfRangeException(nameof(DeOptions.CrossoverRate), cr, "Must be in [0, 1].");
        if (Options.PBestFraction is float pf && !(pf > 0f && pf <= 1f))
            throw new ArgumentOutOfRangeException(nameof(DeOptions.PBestFraction), pf, "Must be in (0, 1].");
        if (Options.ArchiveSize is int arch)
            ArgumentOutOfRangeException.ThrowIfNegative(arch, nameof(DeOptions.ArchiveSize));
        ArgumentOutOfRangeException.ThrowIfLessThan(Options.MemorySize, 1, nameof(DeOptions.MemorySize));
        if (Options.MaxGenerations is int maxGen)
            ArgumentOutOfRangeException.ThrowIfNegative(maxGen, nameof(DeOptions.MaxGenerations));
        if (Options.MaxDuration is TimeSpan maxDur)
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(maxDur, TimeSpan.Zero, nameof(DeOptions.MaxDuration));
        if (Options.MaxDegreeOfParallelism is int maxDeg)
            ArgumentOutOfRangeException.ThrowIfLessThan(maxDeg, 1, nameof(DeOptions.MaxDegreeOfParallelism));

        _problem = problem;
        _minimize = problem.Goal == Goal.Minimize;
        _constrained = problem.HasConstraints;
        _seed = Options.Seed ?? (ulong)Random.Shared.NextInt64();

        var gaDefaults = problem.CreateOptions()
            ?? throw new InvalidOperationException("CreateOptions returned null.");

        int popSize = Options.PopulationSize ?? Math.Clamp(gaDefaults.PopulationSize / 2, 20, 100);
        ArgumentOutOfRangeException.ThrowIfLessThan(popSize, 4, nameof(DeOptions.PopulationSize));
        _initialPopulationSize = popSize;
        PopulationSize = popSize;
        _defaultMaxGenerations = Options.MaxGenerations ?? gaDefaults.MaxGenerations;

        int minPop = Options.MinPopulationSize ?? popSize;
        if (minPop < 4 || minPop > popSize)
            throw new ArgumentOutOfRangeException(nameof(DeOptions.MinPopulationSize), minPop, $"Must be in [4, {popSize}].");
        _minPopulationSize = minPop;

        if (Options.MaxEvaluations is long maxEvals)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(maxEvals, (long)popSize, nameof(DeOptions.MaxEvaluations));
            _lshadeBudget = maxEvals;
        }
        else
        {
            _lshadeBudget = Math.Max((long)popSize, (long)popSize * Math.Max(1, _defaultMaxGenerations));
        }

        _adaptiveF = Options.ScaleFactor is null;
        _adaptiveCr = Options.CrossoverRate is null;
        _fixedF = Options.ScaleFactor ?? 0.5f;
        _fixedCr = Options.CrossoverRate ?? 0.9f;

        if (TGenome.IsSized)
        {
            _shape = problem.CreateShape()
                ?? throw new InvalidOperationException($"{typeof(TGenome).Name} has genes sized at run time: the problem must provide its shape.");
        }

        _current = PopulationStorage.For<TGenome>(popSize, _shape);
        _trial = PopulationStorage.For<TGenome>(popSize, _shape);
        _bestStore = PopulationStorage.For<TGenome>(1, _shape);

        _initialArchiveCapacity = Options.ArchiveSize ?? popSize;
        _archiveCapacity = _initialArchiveCapacity;
        if (_archiveCapacity > 0)
            _archive = PopulationStorage.For<TGenome>(_archiveCapacity, _shape);

        _scores = new double[popSize];
        _trialScores = new double[popSize];
        if (_constrained)
        {
            _violations = new double[popSize];
            _trialViolations = new double[popSize];
        }
        else
        {
            ZeroViolations.Ensure(popSize);
            _violations = [];
            _trialViolations = [];
        }

        if (_adaptiveF || _adaptiveCr)
        {
            _trialF = new float[popSize];
            _trialCr = new float[popSize];
            _memoryF = new double[Options.MemorySize];
            _memoryCr = new double[Options.MemorySize];
            Array.Fill(_memoryF, 0.5);
            Array.Fill(_memoryCr, 0.5);
            _successF = new double[popSize];
            _successCr = new double[popSize];
            _successDelta = new double[popSize];
            _successKind = new byte[popSize];
        }
        else
        {
            _trialF = [];
            _trialCr = [];
            _memoryF = [];
            _memoryCr = [];
            _successF = [];
            _successCr = [];
            _successDelta = [];
            _successKind = [];
        }
        _ranking = new PopulationRanking(_constrained);
        if (Options.Strategy == DeStrategy.CurrentToPBest1 || _minPopulationSize < popSize)
            _ranking.EnsureCapacity(popSize);
        _runner = EngineHelpers.CreateRunner(Options.Parallel, Options.MaxDegreeOfParallelism);

        if (_runner is not null && (long)popSize * _current.RecordSize >= ParallelCopyBytes)
        {
            _copyPlan = new int[popSize];
            _slotSource = new int[_archiveCapacity];
        }
        _copyRange = CopyRange;

        _initRange = InitRange;
        _trialRange = TrialRange;

        long start = Stopwatch.GetTimestamp();
        ForRange(0, popSize, _initRange, ref _ticksPerIndividual);
        Evaluations = popSize;
        UpdateBest();
        _elapsedTicks = Stopwatch.GetElapsedTime(start).Ticks;
    }

    public DeOptions Options { get; }
    public IProblem<TGenome> Problem => _problem;
    public GenomeShape? Shape => _shape;
    public int PopulationSize { get; private set; }
    public int Generation { get; private set; }
    public long Evaluations { get; private set; }
    public TimeSpan Elapsed => TimeSpan.FromTicks(_elapsedTicks);
    public int StagnantGenerations => Generation - _bestGeneration;
    public int BestIndex => _bestIndex;

    /// <summary>Index in the current population of this generation's worst individual (by feasibility first, then score).</summary>
    public int WorstIndex => PopulationStatsCalculator.FindWorstIndex(Scores, Violations, _constrained);

    /// <summary>Returns true when individual <paramref name="a"/> strictly beats <paramref name="b"/> under the problem's goal and constraints.</summary>
    public bool IsBetter(int a, int b)
    {
        if ((uint)a >= (uint)PopulationSize) throw new ArgumentOutOfRangeException(nameof(a));
        if ((uint)b >= (uint)PopulationSize) throw new ArgumentOutOfRangeException(nameof(b));
        double sa = _scores[a], sb = _scores[b];
        if (!_constrained) return SelectionMath.IsBetterScore(sa, sb);
        return SelectionMath.IsBetterPair(sa, _violations[a], sb, _violations[b]);
    }

    /// <summary>Summary fitness and feasibility statistics of the current generation.</summary>
    public PopulationStats GetStats()
        => PopulationStatsCalculator.Compute(Scores, Violations, _minimize, _constrained, ref _statsScratch);
    public double BestFitness => _minimize ? -_bestScore : _bestScore;
    public double BestViolation => _bestViolation;
    public bool BestIsFeasible => _bestViolation == 0;
    public TGenome Best => _bestStore.View<TGenome>(0);
    public int ArchiveCount => _archiveCount;

    /// <summary>Average of the SHADE scale-factor memory (or the fixed <see cref="DeOptions.ScaleFactor"/>).</summary>
    public double MeanScaleFactor => _adaptiveF ? Mean(_memoryF) : _fixedF;

    /// <summary>Average of the SHADE crossover-rate memory (or the fixed <see cref="DeOptions.CrossoverRate"/>).</summary>
    public double MeanCrossoverRate => _adaptiveCr ? Mean(_memoryCr) : _fixedCr;

    public TGenome this[int index]
    {
        get
        {
            if ((uint)index >= (uint)PopulationSize)
                throw new ArgumentOutOfRangeException(nameof(index), index, $"Must be in [0, {PopulationSize}).");
            return _current.ViewUnchecked<TGenome>(index);
        }
    }

    public double GetFitness(int index)
    {
        if ((uint)index >= (uint)PopulationSize)
            throw new ArgumentOutOfRangeException(nameof(index), index, $"Must be in [0, {PopulationSize}).");
        return _minimize ? -_scores[index] : _scores[index];
    }

    public double GetViolation(int index)
    {
        if ((uint)index >= (uint)PopulationSize)
            throw new ArgumentOutOfRangeException(nameof(index), index, $"Must be in [0, {PopulationSize}).");
        return _constrained ? _violations[index] : 0;
    }

    public ReadOnlySpan<double> Scores => _scores.AsSpan(0, PopulationSize);
    public ReadOnlySpan<double> Violations => _constrained ? _violations.AsSpan(0, PopulationSize) : ZeroViolations.Get(PopulationSize);

    public event Action<DifferentialEvolution<TGenome>>? GenerationCompleted;
    public event Action<DifferentialEvolution<TGenome>>? BestImproved;

    public Solution<TGenome> SnapshotBest()
        => new(_bestStore.CopyRecordBytes(0), _shape, BestFitness, _bestViolation);

    /// <summary>Advances the population by one Differential Evolution generation.</summary>
    private static int MaxAdaptiveP(int n) => Math.Max(2, (int)Math.Round(0.2 * n));

    /// <summary>How many of the best individuals current-to-pbest may pick its base from.</summary>
    private int PBestPool(int n)
        => Options.PBestFraction is float pf ? Math.Clamp((int)Math.Round(pf * n), 2, n) : MaxAdaptiveP(n);

    public void Step()
    {
        long start = Stopwatch.GetTimestamp();
        int n = PopulationSize;

        if (Options.Strategy == DeStrategy.CurrentToPBest1)
        {
            _ranking.Invalidate();
            // Materialize the worst-to-best ranking on the caller thread before parallel trial generation (no copy).
            _ranked = _ranking.GetTopOrderArray(Scores, Violations, PBestPool(n));
        }

        ForRange(0, n, _trialRange, ref _ticksPerIndividual);
        SelectAndAdapt();

        Generation++;
        Evaluations += n;

        if (_minPopulationSize < n)
        {
            int target = (int)Math.Round(
                ((double)(_minPopulationSize - _initialPopulationSize) / _lshadeBudget) * Evaluations + _initialPopulationSize);
            if (target < _minPopulationSize) target = _minPopulationSize;
            if (target < n) ShrinkPopulation(target);
        }

        UpdateBest();
        _elapsedTicks += Stopwatch.GetElapsedTime(start).Ticks;

        if (_bestGeneration == Generation) BestImproved?.Invoke(this);
        GenerationCompleted?.Invoke(this);
    }

    private void ShrinkPopulation(int target)
    {
        int n = PopulationSize;
        _ranking.Invalidate();
        int[] order = _ranking.GetOrderArray(Scores, Violations);
        int drop = n - target;
        for (int k = 0; k < target; k++)
        {
            int src = order[drop + k];
            _current.CopyToUnchecked<TGenome>(src, _trial, k);
            _trialScores[k] = _scores[src];
            if (_constrained) _trialViolations[k] = _violations[src];
        }
        (_current, _trial) = (_trial, _current);
        (_scores, _trialScores) = (_trialScores, _scores);
        if (_constrained) (_violations, _trialViolations) = (_trialViolations, _violations);
        PopulationSize = target;

        if (_initialArchiveCapacity > 0)
        {
            _archiveCapacity = (int)Math.Clamp((long)_initialArchiveCapacity * target / _initialPopulationSize, 0, _initialArchiveCapacity);
            if (_archiveCount > _archiveCapacity) _archiveCount = _archiveCapacity;
        }
    }

    public StopReason Run(CancellationToken cancellationToken = default) => Run(_defaultMaxGenerations, cancellationToken);

    public StopReason Run(Func<DifferentialEvolution<TGenome>, bool> stop, CancellationToken cancellationToken = default)
        => Run(_defaultMaxGenerations, stop, cancellationToken);

    public StopReason Run(int generations, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(generations);
        return RunCore(generations, null, cancellationToken);
    }

    public StopReason Run(int maxGenerations, Func<DifferentialEvolution<TGenome>, bool> stop, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxGenerations);
        ArgumentNullException.ThrowIfNull(stop);
        return RunCore(maxGenerations, stop, cancellationToken);
    }

    /// <summary>Replaces the <paramref name="count"/> worst individuals with <paramref name="genome"/> (repaired and scored once).</summary>
    public void Inject(TGenome genome, int count = 1)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, PopulationSize);

        long start = Stopwatch.GetTimestamp();
        Span<int> worst = count <= 64 ? stackalloc int[count] : new int[count];
        SelectionMath.SelectWorst(Scores, Violations, _constrained, worst);

        // Stage in _trial[0] first so Inject is aliasing-safe and exception-safe.
        TGenome.Copy(genome, _trial.ViewUnchecked<TGenome>(0));
        try { _problem.Repair(_trial, 0, 1, _seed, RngStreams.Inject(Generation)); }
        catch (Exception ex) when (ex is not EvaluationException and not OperationCanceledException)
        { EvaluationErrors.ThrowSingle<TGenome>(EngineNames.DifferentialEvolution, "Repair", Generation, -1, _seed, _trial, 0, ex); }
        try { _problem.Evaluate(_trial, _trialScores, _trialViolations, 0, 1); }
        catch (Exception ex) when (ex is not EvaluationException and not OperationCanceledException)
        { EvaluationErrors.ThrowSingle<TGenome>(EngineNames.DifferentialEvolution, "Evaluate", Generation, -1, _seed, _trial, 0, ex); }
        Evaluations++;
        double score = _trialScores[0];
        double violation = _constrained ? _trialViolations[0] : 0;
        for (int k = 0; k < count; k++)
        {
            int dst = worst[k];
            _trial.CopyToUnchecked<TGenome>(0, _current, dst);
            _scores[dst] = score;
            if (_constrained) _violations[dst] = violation;
        }
        UpdateBest();
        _elapsedTicks += Stopwatch.GetElapsedTime(start).Ticks;
    }

    /// <summary>Replaces individual <paramref name="index"/> with <paramref name="genome"/> (repaired and scored).</summary>
    public void Replace(int index, TGenome genome)
    {
        if ((uint)index >= (uint)PopulationSize)
            throw new ArgumentOutOfRangeException(nameof(index), index, $"Must be in [0, {PopulationSize}).");
        long start = Stopwatch.GetTimestamp();
        // Stage in _trial[0] first so Replace is aliasing-safe and exception-safe.
        TGenome.Copy(genome, _trial.ViewUnchecked<TGenome>(0));
        try { _problem.Repair(_trial, 0, 1, _seed, RngStreams.Inject(Generation)); }
        catch (Exception ex) when (ex is not EvaluationException and not OperationCanceledException)
        { EvaluationErrors.ThrowSingle<TGenome>(EngineNames.DifferentialEvolution, "Repair", Generation, index, _seed, _trial, 0, ex); }
        try { _problem.Evaluate(_trial, _trialScores, _trialViolations, 0, 1); }
        catch (Exception ex) when (ex is not EvaluationException and not OperationCanceledException)
        { EvaluationErrors.ThrowSingle<TGenome>(EngineNames.DifferentialEvolution, "Evaluate", Generation, index, _seed, _trial, 0, ex); }
        Evaluations++;
        _trial.CopyToUnchecked<TGenome>(0, _current, index);
        _scores[index] = _trialScores[0];
        if (_constrained) _violations[index] = _trialViolations[0];
        UpdateBest();
        _elapsedTicks += Stopwatch.GetElapsedTime(start).Ticks;
    }

    TimeSpan? IEngineLoop.MaxDuration => Options.MaxDuration;
    long IEngineLoop.ElapsedTicks => _elapsedTicks;

    private StopReason RunCore(int generations, Func<DifferentialEvolution<TGenome>, bool>? stop, CancellationToken cancellationToken)
        => EngineHelpers.Run(this, generations, stop, cancellationToken);

    private void ForRange(int start, int end, Action<int, int> body, ref double ticksPerIndividual)
        => EngineHelpers.ForRange(_runner, start, end, body, ref ticksPerIndividual);

    private void InitRange(int start, int end)
        => EngineHelpers.InitRange(_problem, _current, _scores, _violations, start, end, _seed, EngineNames.DifferentialEvolution);

    private void TrialRange(int start, int end)
    {
        if (start >= end) return;
        int n = PopulationSize;
        int archiveCount = _archiveCount;
        int totalPool = n + archiveCount;
        int memLen = _memoryF.Length;
        DeStrategy strategy = Options.Strategy;
        bool currentToBase = strategy is DeStrategy.CurrentToPBest1 or DeStrategy.CurrentToBest1;
        bool adaptiveF = _adaptiveF, adaptiveCr = _adaptiveCr;
        float fixedF = _fixedF, fixedCr = _fixedCr;
        int fixedPCount = Options.PBestFraction is float pf ? Math.Clamp((int)Math.Round(pf * n), 2, n) : 0;
        int maxAdaptiveP = MaxAdaptiveP(n);
        int bestIndex = _bestIndex;
        int[] ranked = _ranked;

        PopulationStorage current = _current, trial = _trial;
        PopulationStorage? archive = _archive;
        ulong streamKey = Rng.StreamKey(_seed, (ulong)Generation);

        int nextGeneration = Generation + 1;
        // Select donor indices and SHADE parameters one individual ahead so random parent records are prefetched.
        var nextRng = Rng.FromStreamKey(streamKey, (ulong)start);
        PrepareTrial(start, n, totalPool, memLen, strategy, adaptiveF, adaptiveCr, fixedF, fixedCr, fixedPCount, maxAdaptiveP, bestIndex, ranked,
            ref nextRng, out float nextF, out float nextCr, out int nextBase, out int nextR1, out int nextR2);

        for (int i = start; i < end; i++)
        {
            var rng = nextRng;
            float f = nextF, cr = nextCr;
            int baseIdx = nextBase, r1 = nextR1, r2 = nextR2;
            if (i + 1 < end)
            {
                nextRng = Rng.FromStreamKey(streamKey, (ulong)(i + 1));
                PrepareTrial(i + 1, n, totalPool, memLen, strategy, adaptiveF, adaptiveCr, fixedF, fixedCr, fixedPCount, maxAdaptiveP, bestIndex, ranked,
                    ref nextRng, out nextF, out nextCr, out nextBase, out nextR1, out nextR2);
                current.Prefetch<TGenome>(nextBase);
                current.Prefetch<TGenome>(nextR1);
                if (nextR2 < n) current.Prefetch<TGenome>(nextR2);
                else archive!.Prefetch<TGenome>(nextR2 - n);
            }

            if (adaptiveF || adaptiveCr)
            {
                _trialF[i] = f;
                _trialCr[i] = cr;
            }

            TGenome diffB = r2 < n
                ? current.ViewUnchecked<TGenome>(r2)
                : archive!.ViewUnchecked<TGenome>(r2 - n);

            TGenome.DifferentialRecombine(
                current.ViewUnchecked<TGenome>(i),
                current.ViewUnchecked<TGenome>(baseIdx),
                current.ViewUnchecked<TGenome>(r1),
                diffB,
                trial.ViewUnchecked<TGenome>(i),
                f, cr, currentToBase, ref rng);
        }

        if (_problem.HasProblemMutation)
        {
            float mutRate = (float)MeanScaleFactor;
            ulong mutStream = RngStreams.ProblemMutate(nextGeneration);
            try { _problem.Mutate(trial, start, end, mutRate, _seed, mutStream); }
            catch (Exception ex) when (ex is not EvaluationException and not OperationCanceledException)
            { EvaluationErrors.ThrowMutate(_problem, trial, start, end, mutRate, _seed, mutStream, EngineNames.DifferentialEvolution, nextGeneration, ex); }
        }
        ulong repairStream = RngStreams.Repair(nextGeneration);
        try { _problem.Repair(trial, start, end, _seed, repairStream); }
        catch (Exception ex) when (ex is not EvaluationException and not OperationCanceledException)
        { EvaluationErrors.ThrowRepair(_problem, trial, start, end, _seed, repairStream, EngineNames.DifferentialEvolution, nextGeneration, ex); }
        try { _problem.Evaluate(trial, _trialScores, _trialViolations, start, end); }
        catch (Exception ex) when (ex is not EvaluationException and not OperationCanceledException)
        { EvaluationErrors.ThrowEvaluate(_problem, trial, _trialScores, _trialViolations, start, end, EngineNames.DifferentialEvolution, nextGeneration, _seed, ex); }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void PrepareTrial(
        int i, int n, int totalPool, int memLen, DeStrategy strategy,
        bool adaptiveF, bool adaptiveCr, float fixedF, float fixedCr,
        int fixedPCount, int maxAdaptiveP, int bestIndex, int[] ranked,
        ref Rng rng, out float f, out float cr, out int baseIdx, out int r1, out int r2)
    {
        Rng r = rng;
        if (adaptiveF || adaptiveCr)
        {
            int slot = r.NextInt(memLen);
            if (adaptiveF)
            {
                double mF = _memoryF[slot];
                double drawn;
                int tries = 0;
                do
                {
                    double u = ((r.NextUInt64() >> 11) + 0.5) * (1.0 / (1UL << 53));
                    drawn = mF + 0.1 * Math.Tan(Math.PI * (u - 0.5));
                } while (drawn <= 0.0 && ++tries < 32);
                if (!(drawn > 0.0)) drawn = Math.Clamp(mF, 0.05, 1.0);
                else if (drawn > 1.0) drawn = 1.0;
                f = (float)drawn;
            }
            else
            {
                f = fixedF;
            }

            cr = adaptiveCr
                ? (float)Math.Clamp(_memoryCr[slot] + 0.1 * r.NextGaussian(), 0.0, 1.0)
                : fixedCr;
        }
        else
        {
            f = fixedF;
            cr = fixedCr;
        }

        switch (strategy)
        {
            case DeStrategy.CurrentToPBest1:
            {
                int pCount = fixedPCount > 0 ? fixedPCount : 2 + r.NextInt(maxAdaptiveP - 1);
                baseIdx = ranked[n - 1 - r.NextInt(pCount)];
                r1 = PickDistinct1(n, i, ref r);
                r2 = PickDistinct2(totalPool, i, r1, ref r);
                break;
            }
            case DeStrategy.Rand1:
                baseIdx = PickDistinct1(n, i, ref r);
                r1 = PickDistinct2(n, i, baseIdx, ref r);
                r2 = PickDistinct3(totalPool, i, baseIdx, r1, ref r);
                break;
            default: // Best1 or CurrentToBest1
                baseIdx = bestIndex;
                r1 = PickDistinct1(n, i, ref r);
                r2 = PickDistinct2(totalPool, i, r1, ref r);
                break;
        }
        rng = r;
    }

    private void SelectAndAdapt()
    {
        int n = PopulationSize;
        bool constrained = _constrained;
        bool trackAdaptation = _adaptiveF || _adaptiveCr;
        int successCount = 0;
        double sumFeasibleDelta = 0.0;
        double sumViolationDelta = 0.0;
        int feasibleSuccesses = 0;
        int violationSuccesses = 0;
        var archiveRng = new Rng(_seed, RngStreams.Archive, (ulong)Generation);
        // Decisions are made here, in order. The copies they lead to are independent, so large populations only record them.
        int[] plan = _copyPlan;
        bool deferCopies = plan.Length != 0;

        for (int i = 0; i < n; i++)
        {
            double cs = _scores[i], ts = _trialScores[i];
            double cv = constrained ? _violations[i] : 0.0;
            double tv = constrained ? _trialViolations[i] : 0.0;

            bool accept = tv != cv
                ? (tv < cv || (double.IsNaN(cv) && !double.IsNaN(tv)))
                : (ts >= cs || (double.IsNaN(cs) && !double.IsNaN(ts)));
            if (!accept)
            {
                if (deferCopies) plan[i] = Reject;
                continue;
            }

            int archiveSlot = AcceptOnly;
            bool strictlyBetter = SelectionMath.IsBetterPair(ts, tv, cs, cv);
            if (strictlyBetter)
            {
                if (_archiveCapacity > 0)
                {
                    int slot = _archiveCount < _archiveCapacity
                        ? _archiveCount++
                        : archiveRng.NextInt(_archiveCapacity);
                    if (deferCopies) _slotSource[archiveSlot = slot] = i;
                    else _current.CopyToUnchecked<TGenome>(i, _archive!, slot);
                }

                if (trackAdaptation)
                {
                    _successF[successCount] = _trialF[i];
                    _successCr[successCount] = _trialCr[i];
                    if (tv < cv)
                    {
                        double dv = cv - tv;
                        if (!double.IsFinite(dv) || dv < 0.0) dv = 0.0;
                        _successDelta[successCount] = dv;
                        _successKind[successCount] = 1;
                        sumViolationDelta += dv;
                        violationSuccesses++;
                    }
                    else
                    {
                        double df = ts - cs;
                        if (!double.IsFinite(df) || df < 0.0) df = 0.0;
                        _successDelta[successCount] = df;
                        _successKind[successCount] = 0;
                        sumFeasibleDelta += df;
                        feasibleSuccesses++;
                    }
                    successCount++;
                }
            }

            if (deferCopies) plan[i] = archiveSlot;
            else _trial.CopyToUnchecked<TGenome>(i, _current, i);
            _scores[i] = ts;
            if (constrained) _violations[i] = tv;
        }

        if (deferCopies) ForRange(0, n, _copyRange, ref _ticksPerCopy);

        if (trackAdaptation && successCount > 0)
        {
            double numF = 0.0, denF = 0.0;
            double sumCr = 0.0, sumW = 0.0;

            for (int k = 0; k < successCount; k++)
            {
                double w;
                if (_successKind[k] == 1)
                    w = sumViolationDelta > 0.0 ? (_successDelta[k] / sumViolationDelta) * violationSuccesses : 1.0;
                else
                    w = sumFeasibleDelta > 0.0 ? (_successDelta[k] / sumFeasibleDelta) * feasibleSuccesses : 1.0;

                double f = _successF[k];
                numF += w * f * f;
                denF += w * f;

                sumCr += w * _successCr[k];
                sumW += w;
            }

            int idx = _memoryIndex;
            if (_adaptiveF && denF > 0.0)
                _memoryF[idx] = Math.Clamp(numF / denF, 0.05, 1.0);

            if (_adaptiveCr && sumW > 0.0)
                _memoryCr[idx] = Math.Clamp(sumCr / sumW, 0.0, 1.0);

            _memoryIndex = idx + 1 == _memoryF.Length ? 0 : idx + 1;
        }
    }

    private void CopyRange(int start, int end)
    {
        for (int i = start; i < end; i++)
        {
            int slot = _copyPlan[i];
            if (slot == Reject) continue;
            // The parent goes to the archive before its trial overwrites it. A slot given out twice keeps the later parent.
            if (slot >= 0 && _slotSource[slot] == i) _current.CopyToUnchecked<TGenome>(i, _archive!, slot);
            _trial.CopyToUnchecked<TGenome>(i, _current, i);
        }
    }

    private void UpdateBest()
    {
        int n = PopulationSize;
        if (!_constrained)
        {
            int best = SelectionMath.IndexOfMax(_scores.AsSpan(0, n));
            double bestScore = _scores[best];
            _bestIndex = best;
            if (!_hasBest || SelectionMath.IsBetterScore(bestScore, _bestScore))
            {
                _current.CopyToUnchecked<TGenome>(best, _bestStore, 0);
                (_bestScore, _bestViolation, _hasBest, _bestGeneration) = (bestScore, 0.0, true, Generation);
            }
            return;
        }

        int bestIdx = 0;
        double bestS = _scores[0];
        double bestViolation = _violations[0];
        for (int i = 1; i < n; i++)
        {
            double v = _violations[i], s = _scores[i];
            if (SelectionMath.IsBetterPair(s, v, bestS, bestViolation))
            {
                bestIdx = i;
                bestS = s;
                bestViolation = v;
            }
        }
        _bestIndex = bestIdx;
        if (!_hasBest || SelectionMath.IsBetterPair(bestS, bestViolation, _bestScore, _bestViolation))
        {
            _current.CopyToUnchecked<TGenome>(bestIdx, _bestStore, 0);
            (_bestScore, _bestViolation, _hasBest, _bestGeneration) = (bestS, bestViolation, true, Generation);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int PickDistinct1(int bound, int ex0, ref Rng rng)
    {
        int r = rng.NextInt(bound - 1);
        return r >= ex0 ? r + 1 : r;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int PickDistinct2(int bound, int ex0, int ex1, ref Rng rng)
    {
        int r;
        do r = rng.NextInt(bound);
        while (r == ex0 || r == ex1);
        return r;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int PickDistinct3(int bound, int ex0, int ex1, int ex2, ref Rng rng)
    {
        int r;
        do r = rng.NextInt(bound);
        while (r == ex0 || r == ex1 || r == ex2);
        return r;
    }

    private static double Mean(double[] values)
    {
        double sum = 0.0;
        for (int i = 0; i < values.Length; i++)
            sum += values[i];
        return sum / values.Length;
    }
}
