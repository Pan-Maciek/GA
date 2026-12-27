namespace GA;

/// <summary>
/// Elitist multi-objective genetic algorithm (NSGA-II, Deb et al. 2002) with constrained domination for
/// <see cref="IMultiObjectiveProblem{TGenome}"/> problems.
/// </summary>
/// <remarks>
/// Each generation breeds <see cref="PopulationSize"/> offspring using binary crowded tournament selection, repairs
/// and evaluates them in parallel, and selects the best <see cref="PopulationSize"/> survivors from the combined
/// <c>2N</c> parent+offspring pool by non-domination front rank and crowding distance. Individuals in the current
/// population are kept ordered by front, so indices <c>[0, ParetoFrontCount)</c> hold the current Pareto front
/// (ordered by canonical objective 0 descending). Seeded runs are bit-identical sequentially and in parallel, and a
/// steady-state serial generation allocates nothing.
/// </remarks>
public sealed class Nsga2<TGenome> : IEvolutionEngine, IEngineLoop
    where TGenome : IGenome<TGenome>, allows ref struct
{
    private readonly IMultiObjectiveProblem<TGenome> _problem;
    private readonly GenomeShape? _shape;
    private readonly int _objectiveCount;
    private readonly Goal[] _goals;
    private readonly string[] _objectiveNames;
    private readonly bool _constrained;
    private readonly int _geneCount;
    private readonly ulong _seed;
    private readonly int _defaultMaxGenerations;
    private readonly IRate _rate;
    private float _mutationRate;
    private GeometricSkip _mutationSkip;
    private readonly ParallelChunkRunner? _runner;
    private readonly Action<int, int> _initRange;
    private readonly Action<int, int> _breedRange;

    private PopulationStorage _current;
    private readonly PopulationStorage _offspring;
    private PopulationStorage _next;

    // Length 2 * N * M: first N * M holds _current, second N * M holds _offspring.
    private double[] _combinedScores;
    private double[] _nextCombinedScores;
    // Length 2 * N when constrained: first N holds _current, second N holds _offspring.
    private double[] _combinedViolations;
    private double[] _nextCombinedViolations;
    private readonly double[] _combinedCrowding;

    private readonly int[] _ranks;
    private readonly double[] _crowding;
    private readonly NonDominatedSorter _sorter;

    private ulong _frontHash;
    private int _lastFrontChangeGeneration;
    private long _elapsedTicks;
    private double _ticksPerIndividual;

    /// <summary>Creates an NSGA-II engine, adjusting default <see cref="Nsga2Options"/>.</summary>
    public Nsga2(IMultiObjectiveProblem<TGenome> problem, Func<Nsga2Options, Nsga2Options> configure)
        : this(problem, Configure(problem, configure))
    {
    }

    private static Nsga2Options Configure(IMultiObjectiveProblem<TGenome> problem, Func<Nsga2Options, Nsga2Options> configure)
    {
        ArgumentNullException.ThrowIfNull(problem);
        ArgumentNullException.ThrowIfNull(configure);
        return configure(new Nsga2Options())
            ?? throw new ArgumentException("The configure delegate returned null.", nameof(configure));
    }

    /// <summary>Creates an NSGA-II engine for <paramref name="problem"/>.</summary>
    public Nsga2(IMultiObjectiveProblem<TGenome> problem, Nsga2Options? options = null)
    {
        ArgumentNullException.ThrowIfNull(problem);
        Options = options ?? new Nsga2Options();

        int m = problem.ObjectiveCount;
        ArgumentOutOfRangeException.ThrowIfLessThan(m, 2, nameof(problem.ObjectiveCount));
        var goalsSpan = problem.Goals;
        if (goalsSpan.Length != m)
            throw new ArgumentException($"Problem reported {m} objectives, but Goals has length {goalsSpan.Length}.", nameof(problem));
        _goals = goalsSpan.ToArray();
        for (int i = 0; i < m; i++)
        {
            if (_goals[i] is not (Goal.Maximize or Goal.Minimize))
                throw new ArgumentOutOfRangeException(nameof(problem), _goals[i], "Unknown optimization goal.");
        }

        var namesSpan = problem.ObjectiveNames;
        _objectiveNames = namesSpan.Length == m ? namesSpan.ToArray() : [];

        EngineHelpers.ThrowIfNotProbability(Options.CrossoverRate, nameof(Nsga2Options.CrossoverRate));
        if (Options.MaxGenerations is int maxGen)
            ArgumentOutOfRangeException.ThrowIfNegative(maxGen, nameof(Nsga2Options.MaxGenerations));
        if (Options.MaxDuration is TimeSpan maxDur)
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(maxDur, TimeSpan.Zero, nameof(Nsga2Options.MaxDuration));
        if (Options.MaxDegreeOfParallelism is int maxDeg)
            ArgumentOutOfRangeException.ThrowIfLessThan(maxDeg, 1, nameof(Nsga2Options.MaxDegreeOfParallelism));

        _problem = problem;
        _objectiveCount = m;
        _constrained = problem.HasConstraints;
        _seed = Options.Seed ?? (ulong)Random.Shared.NextInt64();

        if (TGenome.IsSized)
        {
            _shape = problem.CreateShape();
            PopulationStorage.CheckShape<TGenome>(_shape);
        }

        var gaDefaults = problem.CreateOptions()
            ?? throw new InvalidOperationException("CreateOptions returned null.");

        int popSize = Options.PopulationSize ?? Math.Max(4, gaDefaults.PopulationSize);
        ArgumentOutOfRangeException.ThrowIfLessThan(popSize, 2, nameof(Nsga2Options.PopulationSize));
        PopulationSize = popSize;
        _defaultMaxGenerations = Options.MaxGenerations ?? gaDefaults.MaxGenerations;

        _geneCount = _shape?.GeneCount ?? TGenome.GeneCount;
        _rate = EngineHelpers.ResolveMutationRate<TGenome>(Options.MutationRate, gaDefaults.MutationRate, _shape, _geneCount);
        _mutationRate = float.NaN;
        UpdateMutationRate();

        _current = PopulationStorage.For<TGenome>(popSize, _shape);
        _offspring = PopulationStorage.For<TGenome>(popSize, _shape);
        _next = PopulationStorage.For<TGenome>(popSize, _shape);

        _combinedScores = new double[2 * popSize * m];
        _nextCombinedScores = new double[2 * popSize * m];
        if (_constrained)
        {
            _combinedViolations = new double[2 * popSize];
            _nextCombinedViolations = new double[2 * popSize];
        }
        else
        {
            ZeroViolations.Ensure(popSize);
            _combinedViolations = [];
            _nextCombinedViolations = [];
        }

        _combinedCrowding = new double[2 * popSize];
        _ranks = new int[popSize];
        _crowding = new double[popSize];
        _sorter = new NonDominatedSorter(2 * popSize, m);
        _runner = EngineHelpers.CreateRunner(Options.Parallel, Options.MaxDegreeOfParallelism);

        _initRange = InitRange;
        _breedRange = BreedRange;

        long start = Stopwatch.GetTimestamp();
        ForRange(0, popSize, _initRange, ref _ticksPerIndividual);
        SelectSurvivors(popSize);
        _frontHash = ComputeFrontHash();
        _lastFrontChangeGeneration = 0;
        _elapsedTicks = Stopwatch.GetElapsedTime(start).Ticks;
    }

    public Nsga2Options Options { get; }
    public IMultiObjectiveProblem<TGenome> Problem => _problem;
    public GenomeShape? Shape => _shape;
    public int ObjectiveCount => _objectiveCount;
    public ReadOnlySpan<Goal> Goals => _goals;
    public ReadOnlySpan<string> ObjectiveNames => _objectiveNames;
    public int PopulationSize { get; }
    public int Generation { get; private set; }
    public TimeSpan Elapsed => TimeSpan.FromTicks(_elapsedTicks);
    public float MutationRate => _mutationRate;

    /// <summary>Generations since the rank-0 front's objective/violation set last changed.</summary>
    public int StagnantGenerations => Generation - _lastFrontChangeGeneration;

    /// <summary>
    /// Number of individuals on the current rank-0 front (occupying indices <c>[0, ParetoFrontCount)</c>, ordered by
    /// canonical objective 0 descending).
    /// </summary>
    public int ParetoFrontCount { get; private set; }

    /// <summary>Whether at least one individual in the population satisfies all constraints (always true when unconstrained).</summary>
    public bool HasFeasible { get; private set; }

    /// <summary>View of individual <paramref name="index"/>; indices <c>[0, ParetoFrontCount)</c> are the current Pareto front.</summary>
    public TGenome this[int index] => _current.View<TGenome>(index);

    /// <summary>Natural objective value of individual <paramref name="index"/> for <paramref name="objective"/> (before any negation for Minimize).</summary>
    public double GetObjective(int index, int objective)
    {
        if ((uint)index >= (uint)PopulationSize)
            throw new ArgumentOutOfRangeException(nameof(index), index, $"Must be in [0, {PopulationSize}).");
        if ((uint)objective >= (uint)_objectiveCount)
            throw new ArgumentOutOfRangeException(nameof(objective), objective, $"Must be in [0, {_objectiveCount}).");
        double score = _combinedScores[index * _objectiveCount + objective];
        return _goals[objective] == Goal.Minimize ? -score : score;
    }

    /// <summary>Copies all natural objective values of individual <paramref name="index"/> into <paramref name="destination"/>.</summary>
    public void GetObjectives(int index, Span<double> destination)
    {
        if ((uint)index >= (uint)PopulationSize)
            throw new ArgumentOutOfRangeException(nameof(index), index, $"Must be in [0, {PopulationSize}).");
        if (destination.Length < _objectiveCount)
            throw new ArgumentException($"Destination must have length at least {_objectiveCount}.", nameof(destination));
        int off = index * _objectiveCount;
        for (int m = 0; m < _objectiveCount; m++)
        {
            double score = _combinedScores[off + m];
            destination[m] = _goals[m] == Goal.Minimize ? -score : score;
        }
    }

    /// <summary>Canonical (higher is better) objective scores of individual <paramref name="index"/>.</summary>
    public ReadOnlySpan<double> GetCanonicalScores(int index)
    {
        if ((uint)index >= (uint)PopulationSize)
            throw new ArgumentOutOfRangeException(nameof(index), index, $"Must be in [0, {PopulationSize}).");
        return _combinedScores.AsSpan(index * _objectiveCount, _objectiveCount);
    }

    /// <summary>Total constraint violation of individual <paramref name="index"/>; 0 when feasible.</summary>
    public double GetViolation(int index)
    {
        if ((uint)index >= (uint)PopulationSize)
            throw new ArgumentOutOfRangeException(nameof(index), index, $"Must be in [0, {PopulationSize}).");
        return _constrained ? _combinedViolations[index] : 0.0;
    }

    /// <summary>Non-domination front index of individual <paramref name="index"/> (0 = Pareto front).</summary>
    public int GetRank(int index) => _ranks[index];

    /// <summary>Crowding distance of individual <paramref name="index"/> within its front.</summary>
    public double GetCrowdingDistance(int index) => _crowding[index];

    /// <summary>Non-domination ranks of the current population.</summary>
    public ReadOnlySpan<int> Ranks => _ranks;

    /// <summary>Crowding distances of the current population.</summary>
    public ReadOnlySpan<double> CrowdingDistances => _crowding;

    /// <summary>Constraint violations of the current population (0 = feasible).</summary>
    public ReadOnlySpan<double> Violations => _constrained ? _combinedViolations.AsSpan(0, PopulationSize) : ZeroViolations.Get(PopulationSize);

    /// <summary>Raised at the end of every <see cref="Step"/>, on the calling thread.</summary>
    public event Action<Nsga2<TGenome>>? GenerationCompleted;

    /// <summary>Copies individual <paramref name="index"/> into an immutable <see cref="ParetoSolution{TGenome}"/>. Allocates.</summary>
    public ParetoSolution<TGenome> Snapshot(int index)
    {
        if ((uint)index >= (uint)PopulationSize)
            throw new ArgumentOutOfRangeException(nameof(index), index, $"Must be in [0, {PopulationSize}).");
        var record = _current.CopyRecordBytes(index);
        var objectives = new double[_objectiveCount];
        GetObjectives(index, objectives);
        return new ParetoSolution<TGenome>(record, _shape, objectives, GetViolation(index), _ranks[index], _crowding[index]);
    }

    /// <summary>Copies every rank-0 individual (<c>[0, ParetoFrontCount)</c>) into immutable <see cref="ParetoSolution{TGenome}"/> objects. Allocates.</summary>
    public ParetoSolution<TGenome>[] SnapshotParetoFront()
    {
        int count = ParetoFrontCount;
        var front = new ParetoSolution<TGenome>[count];
        for (int i = 0; i < count; i++) front[i] = Snapshot(i);
        return front;
    }

    /// <summary>
    /// Exact 2D hypervolume dominated by the feasible rank-0 front relative to natural reference point
    /// (<paramref name="refObjective0"/>, <paramref name="refObjective1"/>). Zero allocations.
    /// </summary>
    /// <remarks>
    /// Only points strictly better than the reference point on both objectives contribute. Returns 0 when no feasible
    /// solution dominates the reference point.
    /// </remarks>
    public double Hypervolume2D(double refObjective0, double refObjective1)
    {
        if (_objectiveCount != 2)
            throw new InvalidOperationException($"Hypervolume2D requires 2 objectives, but this problem has {_objectiveCount}.");
        if (!HasFeasible) return 0.0;

        double r0 = _goals[0] == Goal.Minimize ? -refObjective0 : refObjective0;
        double r1 = _goals[1] == Goal.Minimize ? -refObjective1 : refObjective1;
        if (!double.IsFinite(r0) || !double.IsFinite(r1))
            throw new ArgumentOutOfRangeException(nameof(refObjective0), "Reference point coordinates must be finite.");

        double hv = 0.0;
        double prevS1 = r1;
        int count = ParetoFrontCount;
        // Front 0 is ordered by canonical score 0 descending (so non-dominated score 1 is ascending).
        for (int i = 0; i < count; i++)
        {
            double s0 = _combinedScores[i * 2];
            double s1 = _combinedScores[i * 2 + 1];
            if (!double.IsFinite(s0) || !double.IsFinite(s1)) continue;
            if (s0 <= r0 || s1 <= prevS1) continue;
            hv += (s0 - r0) * (s1 - prevS1);
            prevS1 = s1;
        }
        return hv;
    }

    /// <summary>Advances the population by one NSGA-II generation.</summary>
    public void Step()
    {
        long start = Stopwatch.GetTimestamp();
        UpdateMutationRate();

        ForRange(0, PopulationSize, _breedRange, ref _ticksPerIndividual);
        SelectSurvivors(2 * PopulationSize);

        Generation++;
        ulong hash = ComputeFrontHash();
        if (hash != _frontHash)
        {
            _frontHash = hash;
            _lastFrontChangeGeneration = Generation;
        }
        _elapsedTicks += Stopwatch.GetElapsedTime(start).Ticks;

        GenerationCompleted?.Invoke(this);
    }

    public StopReason Run(CancellationToken cancellationToken = default) => Run(_defaultMaxGenerations, cancellationToken);

    public StopReason Run(Func<Nsga2<TGenome>, bool> stop, CancellationToken cancellationToken = default)
        => Run(_defaultMaxGenerations, stop, cancellationToken);

    public StopReason Run(int generations, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(generations);
        return RunCore(generations, null, cancellationToken);
    }

    public StopReason Run(int maxGenerations, Func<Nsga2<TGenome>, bool> stop, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxGenerations);
        ArgumentNullException.ThrowIfNull(stop);
        return RunCore(maxGenerations, stop, cancellationToken);
    }

    /// <summary>
    /// Replaces the <paramref name="count"/> worst individuals (highest rank first, then lowest crowding distance) with
    /// <paramref name="genome"/> (repaired and evaluated once), then updates ranks and crowding distances.
    /// </summary>
    public void Inject(TGenome genome, int count = 1)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, PopulationSize);

        long start = Stopwatch.GetTimestamp();
        int n = PopulationSize;
        int m = _objectiveCount;

        // Stage in _offspring[0] first so Inject is aliasing-safe and exception-safe.
        TGenome.Copy(genome, _offspring.ViewUnchecked<TGenome>(0));
        try { _problem.Repair(_offspring, 0, 1, _seed, RngStreams.Inject(Generation)); }
        catch (Exception ex) when (ex is not EvaluationException and not OperationCanceledException)
        { EvaluationErrors.ThrowSingle<TGenome>(EngineNames.Nsga2, "Repair", Generation, -1, _seed, _offspring, 0, ex); }
        try
        {
            _problem.Evaluate(_offspring, _combinedScores.AsSpan(n * m, m),
                _constrained ? _combinedViolations.AsSpan(n, 1) : default, 0, 1);
        }
        catch (Exception ex) when (ex is not EvaluationException and not OperationCanceledException)
        { EvaluationErrors.ThrowSingle<TGenome>(EngineNames.Nsga2, "Evaluate", Generation, -1, _seed, _offspring, 0, ex); }

        Span<int> worst = count <= 64 ? stackalloc int[count] : new int[count];
        SelectWorst(worst);

        var srcScores = _combinedScores.AsSpan(n * m, m);
        double violation = _constrained ? _combinedViolations[n] : 0.0;
        for (int k = 0; k < count; k++)
        {
            int dst = worst[k];
            _offspring.CopyToUnchecked<TGenome>(0, _current, dst);
            srcScores.CopyTo(_combinedScores.AsSpan(dst * m, m));
            if (_constrained) _combinedViolations[dst] = violation;
        }

        SelectSurvivors(n);
        _frontHash = ComputeFrontHash();
        _elapsedTicks += Stopwatch.GetElapsedTime(start).Ticks;
    }

    /// <summary>Replaces individual <paramref name="index"/> with <paramref name="genome"/> (repaired and evaluated), then updates ranks and crowding distances.</summary>
    public void Replace(int index, TGenome genome)
    {
        if ((uint)index >= (uint)PopulationSize)
            throw new ArgumentOutOfRangeException(nameof(index), index, $"Must be in [0, {PopulationSize}).");
        long start = Stopwatch.GetTimestamp();
        int n = PopulationSize;
        int m = _objectiveCount;

        // Stage in _offspring[0] first so Replace is aliasing-safe and exception-safe.
        TGenome.Copy(genome, _offspring.ViewUnchecked<TGenome>(0));
        try { _problem.Repair(_offspring, 0, 1, _seed, RngStreams.Inject(Generation)); }
        catch (Exception ex) when (ex is not EvaluationException and not OperationCanceledException)
        { EvaluationErrors.ThrowSingle<TGenome>(EngineNames.Nsga2, "Repair", Generation, index, _seed, _offspring, 0, ex); }
        try
        {
            _problem.Evaluate(_offspring, _combinedScores.AsSpan(n * m, m),
                _constrained ? _combinedViolations.AsSpan(n, 1) : default, 0, 1);
        }
        catch (Exception ex) when (ex is not EvaluationException and not OperationCanceledException)
        { EvaluationErrors.ThrowSingle<TGenome>(EngineNames.Nsga2, "Evaluate", Generation, index, _seed, _offspring, 0, ex); }

        _offspring.CopyToUnchecked<TGenome>(0, _current, index);
        _combinedScores.AsSpan(n * m, m).CopyTo(_combinedScores.AsSpan(index * m, m));
        if (_constrained) _combinedViolations[index] = _combinedViolations[n];

        SelectSurvivors(n);
        _frontHash = ComputeFrontHash();
        _elapsedTicks += Stopwatch.GetElapsedTime(start).Ticks;
    }

    /// <summary>Fills <paramref name="worst"/> with the worst individuals (highest rank, then lowest crowding distance).</summary>
    private void SelectWorst(Span<int> worst)
    {
        int k = worst.Length;
        int filled = 0;
        for (int i = PopulationSize - 1; i >= 0; i--)
        {
            if (filled == k && !IsWorse(i, worst[k - 1])) continue;
            int pos = filled < k ? filled++ : k - 1;
            while (pos > 0 && IsWorse(i, worst[pos - 1]))
            {
                worst[pos] = worst[pos - 1];
                pos--;
            }
            worst[pos] = i;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool IsWorse(int a, int b)
    {
        int ra = _ranks[a], rb = _ranks[b];
        if (ra != rb) return ra > rb;
        double ca = _crowding[a], cb = _crowding[b];
        if (ca != cb) return ca < cb;
        return a > b;
    }

    TimeSpan? IEngineLoop.MaxDuration => Options.MaxDuration;
    long IEngineLoop.ElapsedTicks => _elapsedTicks;

    private StopReason RunCore(int generations, Func<Nsga2<TGenome>, bool>? stop, CancellationToken cancellationToken)
        => EngineHelpers.Run(this, generations, stop, cancellationToken);

    private void UpdateMutationRate()
        => EngineHelpers.UpdateMutationRate(_rate, new RateContext(Generation, _defaultMaxGenerations, StagnantGenerations, _geneCount),
            nameof(Nsga2Options.MutationRate), ref _mutationRate, ref _mutationSkip);

    private void ForRange(int start, int end, Action<int, int> body, ref double ticksPerIndividual)
        => EngineHelpers.ForRange(_runner, start, end, body, ref ticksPerIndividual);

    private void InitRange(int start, int end)
    {
        try { _problem.Randomize(_current, start, end, _seed, RngStreams.Randomize); }
        catch (Exception ex) when (ex is not EvaluationException and not OperationCanceledException)
        { EvaluationErrors.ThrowRandomize(_problem, _current, start, end, _seed, RngStreams.Randomize, EngineNames.Nsga2, 0, ex); }

        try { _problem.Initialize(_current, start, end, _seed, RngStreams.Initialize); }
        catch (Exception ex) when (ex is not EvaluationException and not OperationCanceledException)
        { EvaluationErrors.ThrowInitialize(_problem, _current, start, end, _seed, RngStreams.Initialize, EngineNames.Nsga2, 0, ex); }

        try { _problem.Repair(_current, start, end, _seed, RngStreams.Repair(0)); }
        catch (Exception ex) when (ex is not EvaluationException and not OperationCanceledException)
        { EvaluationErrors.ThrowRepair(_problem, _current, start, end, _seed, RngStreams.Repair(0), EngineNames.Nsga2, 0, ex); }

        Span<double> scores = _combinedScores.AsSpan(0, PopulationSize * _objectiveCount);
        Span<double> violations = _constrained ? _combinedViolations.AsSpan(0, PopulationSize) : default;
        try { _problem.Evaluate(_current, scores, violations, start, end); }
        catch (Exception ex) when (ex is not EvaluationException and not OperationCanceledException)
        { EvaluationErrors.ThrowEvaluate(_problem, _current, scores, violations, start, end, EngineNames.Nsga2, 0, _seed, ex); }
    }

    private void BreedRange(int start, int end)
    {
        if (start >= end) return;
        int n = PopulationSize;
        int m = _objectiveCount;
        int nextGeneration = Generation + 1;
        float crossoverRate = Options.CrossoverRate;
        PopulationStorage current = _current, offspring = _offspring;
        GeometricSkip mutationSkip = _mutationSkip;
        ulong streamKey = Rng.StreamKey(_seed, (ulong)Generation);

        bool problemCrossover = _problem.HasProblemCrossover;
        bool replaceMutation = _problem.ReplaceGenomeMutation;

        var nextRng = Rng.FromStreamKey(streamKey, (ulong)start);
        var (nextA, nextB) = SelectParents(n, ref nextRng);
        int crossoverIndex = -1;
        try
        {
            for (int i = start; i < end; i++)
            {
                var rng = nextRng;
                int pa = nextA, pb = nextB;
                if (i + 1 < end)
                {
                    nextRng = Rng.FromStreamKey(streamKey, (ulong)(i + 1));
                    (nextA, nextB) = SelectParents(n, ref nextRng);
                    current.Prefetch<TGenome>(nextA);
                    current.Prefetch<TGenome>(nextB);
                }

                TGenome child = offspring.ViewUnchecked<TGenome>(i);
                if (rng.NextFloat() < crossoverRate)
                {
                    if (problemCrossover)
                    {
                        crossoverIndex = i;
                        _problem.Crossover(current, pa, pb, offspring, i, ref rng);
                        crossoverIndex = -1;
                    }
                    else
                        TGenome.Crossover(current.ViewUnchecked<TGenome>(pa), current.ViewUnchecked<TGenome>(pb), child, ref rng);
                }
                else
                    current.CopyToUnchecked<TGenome>(pa, offspring, i);

                if (!replaceMutation)
                    TGenome.Mutate(child, mutationSkip, ref rng);
            }
        }
        catch (Exception ex) when (crossoverIndex >= 0 && ex is not EvaluationException and not OperationCanceledException)
        {
            EvaluationErrors.ThrowSingle<TGenome>(EngineNames.Nsga2, "Crossover", nextGeneration, crossoverIndex, _seed, offspring, crossoverIndex, ex);
        }

        if (_problem.HasProblemMutation)
        {
            ulong mutStream = RngStreams.ProblemMutate(nextGeneration);
            try { _problem.Mutate(offspring, start, end, _mutationRate, _seed, mutStream); }
            catch (Exception ex) when (ex is not EvaluationException and not OperationCanceledException)
            { EvaluationErrors.ThrowMutate(_problem, offspring, start, end, _mutationRate, _seed, mutStream, EngineNames.Nsga2, nextGeneration, ex); }
        }
        ulong repairStream = RngStreams.Repair(nextGeneration);
        try { _problem.Repair(offspring, start, end, _seed, repairStream); }
        catch (Exception ex) when (ex is not EvaluationException and not OperationCanceledException)
        { EvaluationErrors.ThrowRepair(_problem, offspring, start, end, _seed, repairStream, EngineNames.Nsga2, nextGeneration, ex); }

        Span<double> scores = _combinedScores.AsSpan(n * m, n * m);
        Span<double> violations = _constrained ? _combinedViolations.AsSpan(n, n) : default;
        try { _problem.Evaluate(offspring, scores, violations, start, end); }
        catch (Exception ex) when (ex is not EvaluationException and not OperationCanceledException)
        { EvaluationErrors.ThrowEvaluate(_problem, offspring, scores, violations, start, end, EngineNames.Nsga2, nextGeneration, _seed, ex); }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private (int Pa, int Pb) SelectParents(int n, ref Rng rng)
    {
        Rng r = rng;
        int pa = CrowdedTournament(n, ref r);
        int pb = CrowdedTournament(n, ref r);
        if (pb == pa && n > 1)
            pb = CrowdedTournament(n, ref r);
        rng = r;
        return (pa, pb);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int CrowdedTournament(int n, ref Rng rng)
    {
        int a = rng.NextInt(n);
        int b = rng.NextInt(n - 1);
        if (b >= a) b++;

        int ra = _ranks[a], rb = _ranks[b];
        if (ra != rb) return ra < rb ? a : b;
        double ca = _crowding[a], cb = _crowding[b];
        if (ca != cb) return ca > cb ? a : b;
        return (rng.NextUInt64() & 1) == 0 ? a : b;
    }

    private void SelectSurvivors(int poolCount)
    {
        int n = PopulationSize;
        int m = _objectiveCount;
        int frontCount = _sorter.Sort(_combinedScores, _combinedViolations, poolCount, n, _constrained, out int feasibleCount);
        HasFeasible = feasibleCount > 0;

        int written = 0;
        int paretoCount = 0;

        bool biObjectiveFeasible = m == 2 && HasFeasible;
        for (int f = 0; f < frontCount && written < n; f++)
        {
            Span<int> front = _sorter.GetFrontMutable(f);
            bool alreadySorted2D = biObjectiveFeasible && written < feasibleCount;
            if (alreadySorted2D)
                _sorter.ComputeCrowdingDistance2DSorted(front, _combinedScores, _combinedCrowding);
            else
                _sorter.ComputeCrowdingDistance(front, _combinedScores, _combinedCrowding);

            int take = Math.Min(front.Length, n - written);
            if (take < front.Length || f > 0)
                front.Sort(new NonDominatedSorter.CrowdingDescComparer(_combinedCrowding));

            Span<int> chosen = front[..take];
            if (f == 0)
            {
                if (!alreadySorted2D || take < front.Length)
                    chosen.Sort(new NonDominatedSorter.CanonicalObjective0DescComparer(_combinedScores, m));
                paretoCount = take;
            }

            for (int k = 0; k < take; k++)
            {
                int src = chosen[k];
                if (src < n) _current.CopyToUnchecked<TGenome>(src, _next, written);
                else _offspring.CopyToUnchecked<TGenome>(src - n, _next, written);

                _combinedScores.AsSpan(src * m, m).CopyTo(_nextCombinedScores.AsSpan(written * m, m));
                if (_constrained) _nextCombinedViolations[written] = _combinedViolations[src];
                _ranks[written] = f;
                _crowding[written] = _combinedCrowding[src];
                written++;
            }
        }

        (_current, _next) = (_next, _current);
        (_combinedScores, _nextCombinedScores) = (_nextCombinedScores, _combinedScores);
        if (_constrained) (_combinedViolations, _nextCombinedViolations) = (_nextCombinedViolations, _combinedViolations);
        ParetoFrontCount = paretoCount;
    }

    private ulong ComputeFrontHash()
    {
        ulong hash = 14695981039346656037UL;
        int count = ParetoFrontCount;
        int m = _objectiveCount;
        hash = (hash ^ (ulong)count) * 1099511628211UL;
        for (int i = 0; i < count; i++)
        {
            int off = i * m;
            for (int o = 0; o < m; o++)
                hash = (hash ^ (ulong)BitConverter.DoubleToInt64Bits(_combinedScores[off + o])) * 1099511628211UL;
            if (_constrained)
                hash = (hash ^ (ulong)BitConverter.DoubleToInt64Bits(_combinedViolations[i])) * 1099511628211UL;
        }
        return hash;
    }
}
