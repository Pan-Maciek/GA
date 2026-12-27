namespace GA;

/// <summary>Factory helpers for <see cref="CmaEs{TGenome}"/> on self-evaluating genomes.</summary>
public static class CmaEs
{
    /// <summary>Creates a CMA-ES engine for a genome that declares its own [Fitness] method.</summary>
    public static CmaEs<TGenome> Create<TGenome>(CmaOptions? options = null)
        where TGenome : ISelfEvaluatingGenome<TGenome>, IRealGenome<TGenome>, allows ref struct
        => new(TGenome.DefaultProblem, options);

    /// <summary>Creates a CMA-ES engine for a self-evaluating genome, adjusting the default options.</summary>
    public static CmaEs<TGenome> Create<TGenome>(Func<CmaOptions, CmaOptions> configure)
        where TGenome : ISelfEvaluatingGenome<TGenome>, IRealGenome<TGenome>, allows ref struct
        => new(TGenome.DefaultProblem, configure);

    /// <summary>Creates a CMA-ES engine for a self-evaluating genome with genes sized at run time.</summary>
    public static CmaEs<TGenome> Create<TGenome>(GenomeShape shape, CmaOptions? options = null)
        where TGenome : ISelfEvaluatingGenome<TGenome>, IRealGenome<TGenome>, allows ref struct
    {
        ArgumentNullException.ThrowIfNull(shape);
        return new(TGenome.CreateProblem(shape), options);
    }

    /// <summary>Creates a CMA-ES engine for a self-evaluating genome with genes sized at run time, adjusting the default options.</summary>
    public static CmaEs<TGenome> Create<TGenome>(GenomeShape shape, Func<CmaOptions, CmaOptions> configure)
        where TGenome : ISelfEvaluatingGenome<TGenome>, IRealGenome<TGenome>, allows ref struct
    {
        ArgumentNullException.ThrowIfNull(shape);
        return new(TGenome.CreateProblem(shape), configure);
    }
}

/// <summary>
/// CMA-ES (covariance matrix adaptation evolution strategy) with restarts, for genomes made of real numbers only
/// (<see cref="IRealGenome{TSelf}"/>). Every generation is sampled from a normal distribution, which then moves to the better half
/// and learns its shape: which numbers depend on each other and how far to step in each direction.
/// </summary>
/// <remarks>
/// <para>
/// Strong up to a few hundred numbers that depend on each other or have very different scales. The matrix takes n² memory and up
/// to O(n²) time per individual, so <see cref="DifferentialEvolution{TGenome}"/> suits larger genomes better.
/// </para>
/// <para>
/// Only the domains of the genes matter: the genome's mutation and crossover operators and the problem's [Mutation] and
/// [Crossover] methods are not used. A [Repair] method changes what is evaluated and stored, not what the
/// distribution learns from. Seeded runs are identical sequentially and in parallel; a serial generation allocates nothing, except when a restart enlarges the population.
/// </para>
/// </remarks>
public sealed class CmaEs<TGenome> : IEvolutionEngine, IEngineLoop
    where TGenome : IRealGenome<TGenome>, allows ref struct
{
    private const int MinPopulation = 4, MaxGrowth = 512;

    private readonly IProblem<TGenome> _problem;
    private readonly GenomeShape? _shape;
    private readonly bool _minimize;
    private readonly bool _constrained;
    private readonly ulong _seed;
    private readonly int _defaultMaxGenerations;
    private readonly int _firstPopulation;
    private readonly ParallelChunkRunner? _runner;
    private readonly Action<int, int> _sampleRange;
    private readonly CmaDistribution _distribution;
    private readonly PopulationRanking _ranking;

    private PopulationStorage _current, _next;
    private double[] _scores, _nextScores;
    private double[] _violations, _nextViolations;
    private int _nextPopulation; // of the next generation; differs from PopulationSize right after a restart

    private readonly PopulationStorage _bestStore;
    private int _bestIndex;
    private double _bestScore;
    private double _bestViolation;
    private bool _hasBest;
    private int _bestGeneration;
    private long _elapsedTicks;
    private double _ticksPerIndividual;
    private double[]? _statsScratch;

    /// <summary>Creates a CMA-ES engine, adjusting the default <see cref="CmaOptions"/>.</summary>
    public CmaEs(IProblem<TGenome> problem, Func<CmaOptions, CmaOptions> configure)
        : this(problem, Configure(problem, configure))
    {
    }

    private static CmaOptions Configure(IProblem<TGenome> problem, Func<CmaOptions, CmaOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(problem);
        ArgumentNullException.ThrowIfNull(configure);
        return configure(new CmaOptions())
            ?? throw new ArgumentException("The configure delegate returned null.", nameof(configure));
    }

    /// <summary>
    /// Creates a CMA-ES engine for <paramref name="problem"/> and evaluates a first random population, including the individuals
    /// of an [Initialize] method. The search starts at the best of them.
    /// </summary>
    public CmaEs(IProblem<TGenome> problem, CmaOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(problem);
        Options = options ?? new CmaOptions();
        if (!(Options.InitialStepSize > 0 && Options.InitialStepSize <= 1))
            throw new ArgumentOutOfRangeException(nameof(CmaOptions.InitialStepSize), Options.InitialStepSize, "Must be in (0, 1].");
        if (!(Options.PopulationGrowth >= 1 && Options.PopulationGrowth <= 10))
            throw new ArgumentOutOfRangeException(nameof(CmaOptions.PopulationGrowth), Options.PopulationGrowth, "Must be in [1, 10].");
        if (Options.MaxGenerations is int maxGenerations)
            ArgumentOutOfRangeException.ThrowIfNegative(maxGenerations, nameof(CmaOptions.MaxGenerations));
        if (Options.MaxDuration is TimeSpan maxDuration)
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(maxDuration, TimeSpan.Zero, nameof(CmaOptions.MaxDuration));
        if (Options.MaxDegreeOfParallelism is int maxDegree)
            ArgumentOutOfRangeException.ThrowIfLessThan(maxDegree, 1, nameof(CmaOptions.MaxDegreeOfParallelism));

        _problem = problem;
        _minimize = problem.Goal == Goal.Minimize;
        _constrained = problem.HasConstraints;
        _seed = Options.Seed ?? (ulong)Random.Shared.NextInt64();
        _shape = TGenome.IsSized ? problem.CreateShape() : null;
        PopulationStorage.CheckShape<TGenome>(_shape);
        _defaultMaxGenerations = Options.MaxGenerations
            ?? (problem.CreateOptions() ?? throw new InvalidOperationException("CreateOptions returned null.")).MaxGenerations;

        int coordinates = TGenome.CoordinateCount(_shape);
        _firstPopulation = Options.PopulationSize ?? MinPopulation + (int)(3 * Math.Log(coordinates));
        ArgumentOutOfRangeException.ThrowIfLessThan(_firstPopulation, MinPopulation, nameof(CmaOptions.PopulationSize));
        _nextPopulation = _firstPopulation;

        _distribution = new CmaDistribution(coordinates);
        _ranking = new PopulationRanking(_constrained);
        _runner = EngineHelpers.CreateRunner(Options.Parallel, Options.MaxDegreeOfParallelism);
        _sampleRange = SampleRange;
        _bestStore = PopulationStorage.For<TGenome>(1, _shape);
        AllocateNext();
        (_current, _scores, _violations) = (_next, _nextScores, _nextViolations);

        long start = Stopwatch.GetTimestamp();
        ForRange(0, _firstPopulation, InitRange, ref _ticksPerIndividual);
        AllocateNext();
        Evaluations = _firstPopulation;
        UpdateBest();
        TGenome.GetCoordinates(_current.View<TGenome>(_bestIndex), _distribution.Mean);
        _distribution.Reset(_firstPopulation, Options.InitialStepSize);
        _elapsedTicks = Stopwatch.GetElapsedTime(start).Ticks;
    }

    [MemberNotNull(nameof(_next), nameof(_nextScores), nameof(_nextViolations))]
    private void AllocateNext()
    {
        int size = _nextPopulation;
        _next = PopulationStorage.For<TGenome>(size, _shape);
        _nextScores = new double[size];
        _nextViolations = _constrained ? new double[size] : [];
        if (!_constrained) ZeroViolations.Ensure(size);
        _ranking.EnsureCapacity(size);
    }

    public CmaOptions Options { get; }
    public IProblem<TGenome> Problem => _problem;

    /// <summary>The sizes of a genome with genes sized at run time; null for the others.</summary>
    public GenomeShape? Shape => _shape;

    /// <summary>The individuals of the current generation. Grows with every restart, see <see cref="CmaOptions.PopulationGrowth"/>.</summary>
    public int PopulationSize => _scores.Length;

    /// <summary>
    /// How many individuals the next <see cref="Step"/> evaluates: <see cref="PopulationSize"/>, unless it starts again with a
    /// larger population. For keeping to an evaluation budget: <c>stop: e =&gt; e.Evaluations + e.NextPopulationSize &gt; budget</c>.
    /// </summary>
    public int NextPopulationSize => HasConverged && Options.Restart ? GrownPopulation() : _nextPopulation;
    public int Generation { get; private set; }
    public long Evaluations { get; private set; }
    public TimeSpan Elapsed => TimeSpan.FromTicks(_elapsedTicks);
    public int StagnantGenerations => Generation - _bestGeneration;

    /// <summary>How often the search has started again; see <see cref="CmaOptions.Restart"/>.</summary>
    public int Restarts { get; private set; }

    /// <summary>
    /// Whether the search has converged: the steps or the differences in fitness are negligible, nothing has improved for long, or the
    /// covariance matrix has degenerated. With <see cref="CmaOptions.Restart"/>, the next <see cref="Step"/> then starts again.
    /// </summary>
    public bool HasConverged => _distribution.HasConverged;

    /// <summary>The step size σ, as a fraction of the genes' domains.</summary>
    public double StepSize => _distribution.StepSize;

    /// <summary>How elongated the distribution has become: its longest axis divided by its shortest. 1 = a sphere.</summary>
    public double AxisRatio => _distribution.AxisRatio;

    /// <summary>Index in the current population of this generation's best individual.</summary>
    public int BestIndex => _bestIndex;

    /// <summary>Index in the current population of this generation's worst individual (by feasibility first, then score).</summary>
    public int WorstIndex => PopulationStatsCalculator.FindWorstIndex(_scores, _violations, _constrained);

    /// <summary>Fitness of the best individual ever seen, over all restarts, as returned by the [Fitness] method.</summary>
    public double BestFitness => _minimize ? -_bestScore : _bestScore;

    /// <summary>Total constraint violation of <see cref="Best"/>; 0 when it is feasible (or there are no constraints).</summary>
    public double BestViolation => _bestViolation;
    public bool BestIsFeasible => _bestViolation == 0;

    /// <summary>The best individual ever seen, in a buffer of its own. A live view: it shows the new best after an improvement.</summary>
    public TGenome Best => _bestStore.View<TGenome>(0);

    /// <summary>View of individual <paramref name="index"/> of the current generation; valid until the next <see cref="Step"/>.</summary>
    public TGenome this[int index] => _current.View<TGenome>(index);

    /// <summary>Fitness of individual <paramref name="index"/>, as returned by the [Fitness] method.</summary>
    public double GetFitness(int index) => _minimize ? -_scores[index] : _scores[index];

    /// <summary>Total constraint violation of individual <paramref name="index"/>; 0 when feasible.</summary>
    public double GetViolation(int index) => Violations[index];

    /// <summary>Canonical scores (higher is better) of the current population.</summary>
    public ReadOnlySpan<double> Scores => _scores;

    /// <summary>Total constraint violations (0 = feasible) of the current population.</summary>
    public ReadOnlySpan<double> Violations => _constrained ? _violations : ZeroViolations.Get(_scores.Length);

    /// <summary>Summary fitness and feasibility statistics of the current generation.</summary>
    public PopulationStats GetStats()
        => PopulationStatsCalculator.Compute(_scores, _violations, _minimize, _constrained, ref _statsScratch);

    /// <summary>Raised at the end of every <see cref="Step"/>, after <see cref="BestImproved"/>, on the thread that called it.</summary>
    public event Action<CmaEs<TGenome>>? GenerationCompleted;

    /// <summary>Raised like <see cref="GenerationCompleted"/>, but only after generations that improved <see cref="Best"/>.</summary>
    public event Action<CmaEs<TGenome>>? BestImproved;

    /// <summary>Copies <see cref="Best"/> into a <see cref="Solution{TGenome}"/> that never changes afterwards. Allocates.</summary>
    public Solution<TGenome> SnapshotBest()
        => new(_bestStore.CopyRecordBytes(0), _shape, BestFitness, _bestViolation);

    /// <summary>Samples and evaluates one generation and adapts the distribution to it.</summary>
    public void Step()
    {
        long start = Stopwatch.GetTimestamp();
        if (HasConverged && Options.Restart) StartAgain();
        if (_next.Size != _nextPopulation) AllocateNext();
        int population = _nextPopulation;
        ForRange(0, population, _sampleRange, ref _ticksPerIndividual);

        (_current, _next) = (_next, _current);
        (_scores, _nextScores) = (_nextScores, _scores);
        (_violations, _nextViolations) = (_nextViolations, _violations);
        Generation++;
        Evaluations += population;
        _ranking.Invalidate();
        _distribution.Update(_ranking.Get(_scores, Violations)[..population], _scores, Violations);
        UpdateBest();
        _elapsedTicks += Stopwatch.GetElapsedTime(start).Ticks;

        if (_bestGeneration == Generation) BestImproved?.Invoke(this);
        GenerationCompleted?.Invoke(this);
    }

    private int GrownPopulation()
        => (int)Math.Min(Math.Min((double)_firstPopulation * MaxGrowth, int.MaxValue / 2), Math.Ceiling(_nextPopulation * Options.PopulationGrowth));

    private void StartAgain()
    {
        _nextPopulation = GrownPopulation();
        var rng = new Rng(_seed, RngStreams.CmaRestart, (ulong)Restarts);
        foreach (ref double x in _distribution.Mean) x = rng.NextDouble();
        _distribution.Reset(_nextPopulation, Options.InitialStepSize);
        Restarts++;
    }

    private void InitRange(int start, int end)
        => EngineHelpers.InitRange(_problem, _current, _scores, _violations, start, end, _seed, EngineNames.CmaEs);

    private void SampleRange(int start, int end)
    {
        if (start >= end) return;
        ulong streamKey = Rng.StreamKey(_seed, (ulong)Generation);
        for (int i = start; i < end; i++)
        {
            var rng = Rng.FromStreamKey(streamKey, (ulong)i);
            TGenome.SetCoordinates(_next.ViewUnchecked<TGenome>(i), _distribution.Sample(i, ref rng));
        }

        int nextGeneration = Generation + 1;
        ulong repairStream = RngStreams.Repair(nextGeneration);
        try { _problem.Repair(_next, start, end, _seed, repairStream); }
        catch (Exception ex) when (ex is not EvaluationException and not OperationCanceledException)
        { EvaluationErrors.ThrowRepair(_problem, _next, start, end, _seed, repairStream, EngineNames.CmaEs, nextGeneration, ex); }
        try { _problem.Evaluate(_next, _nextScores, _nextViolations, start, end); }
        catch (Exception ex) when (ex is not EvaluationException and not OperationCanceledException)
        { EvaluationErrors.ThrowEvaluate(_problem, _next, _nextScores, _nextViolations, start, end, EngineNames.CmaEs, nextGeneration, _seed, ex); }
    }

    private void UpdateBest()
    {
        var violations = Violations;
        int best = 0;
        if (!_constrained) best = SelectionMath.IndexOfMax(_scores);
        else
        {
            for (int i = 1; i < _scores.Length; i++)
                if (SelectionMath.IsBetterPair(_scores[i], violations[i], _scores[best], violations[best])) best = i;
        }
        _bestIndex = best;
        if (_hasBest && !SelectionMath.IsBetterPair(_scores[best], violations[best], _bestScore, _bestViolation)) return;
        _current.CopyTo<TGenome>(best, _bestStore, 0);
        (_bestScore, _bestViolation, _hasBest, _bestGeneration) = (_scores[best], violations[best], true, Generation);
    }

    /// <summary>Runs up to the default generation budget, <see cref="CmaOptions.MaxGenerations"/>.</summary>
    public StopReason Run(CancellationToken cancellationToken = default) => Run(_defaultMaxGenerations, cancellationToken);

    /// <summary>Runs until <paramref name="stop"/> returns true, up to the default generation budget. It is asked before each generation.</summary>
    public StopReason Run(Func<CmaEs<TGenome>, bool> stop, CancellationToken cancellationToken = default)
        => Run(_defaultMaxGenerations, stop, cancellationToken);

    /// <summary>Runs <paramref name="generations"/> further generations.</summary>
    public StopReason Run(int generations, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(generations);
        return EngineHelpers.Run(this, generations, null, cancellationToken);
    }

    /// <summary>Runs until <paramref name="stop"/> returns true, up to <paramref name="maxGenerations"/> further generations.</summary>
    public StopReason Run(int maxGenerations, Func<CmaEs<TGenome>, bool> stop, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxGenerations);
        ArgumentNullException.ThrowIfNull(stop);
        return EngineHelpers.Run(this, maxGenerations, stop, cancellationToken);
    }

    TimeSpan? IEngineLoop.MaxDuration => Options.MaxDuration;
    long IEngineLoop.ElapsedTicks => _elapsedTicks;

    private void ForRange(int start, int end, Action<int, int> body, ref double ticksPerIndividual)
        => EngineHelpers.ForRange(_runner, start, end, body, ref ticksPerIndividual);
}
