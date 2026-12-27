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
public sealed class DifferentialEvolution<TGenome>
    where TGenome : IGenome<TGenome>, allows ref struct
{
    private const ulong RandomizeStream = ulong.MaxValue;
    private const ulong InitializeStream = 1UL << 63;
    private const ulong ArchiveStream = (1UL << 62) + 1;

    private static ulong RepairStream(int generation) => ulong.MaxValue - 1 - (ulong)generation;
    private static ulong InjectStream(int generation) => (1UL << 61) + (ulong)generation;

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

    private readonly PopulationStorage _current;
    private readonly PopulationStorage _trial;
    private readonly PopulationStorage? _archive;
    private readonly int _archiveCapacity;
    private int _archiveCount;

    private readonly double[] _scores;
    private readonly double[] _trialScores;
    private readonly double[] _violations;
    private readonly double[] _trialViolations;
    private readonly float[] _trialF;
    private readonly float[] _trialCr;
    private readonly double[] _memoryF;
    private readonly double[] _memoryCr;
    private readonly double[] _successF;
    private readonly double[] _successCr;
    private readonly double[] _successDelta;
    private readonly byte[] _successKind; // 0 = feasible fitness gain, 1 = constraint violation reduction
    private int _memoryIndex;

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
        PopulationSize = popSize;
        _defaultMaxGenerations = Options.MaxGenerations ?? gaDefaults.MaxGenerations;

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

        _archiveCapacity = Options.ArchiveSize ?? popSize;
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
        _ranking = new PopulationRanking(_constrained);
        if (Options.Strategy == DeStrategy.CurrentToPBest1)
            _ranked = new int[popSize];

        int effectiveDegree = Options.Parallel
            ? Math.Min(Options.MaxDegreeOfParallelism ?? Environment.ProcessorCount, Environment.ProcessorCount)
            : 1;
        if (effectiveDegree > 1)
            _runner = new ParallelChunkRunner(effectiveDegree - 1);

        _initRange = InitRange;
        _trialRange = TrialRange;

        long start = Stopwatch.GetTimestamp();
        ForRange(0, popSize, _initRange, ref _ticksPerIndividual);
        UpdateBest();
        _elapsedTicks = Stopwatch.GetElapsedTime(start).Ticks;
    }

    public DeOptions Options { get; }
    public IProblem<TGenome> Problem => _problem;
    public GenomeShape? Shape => _shape;
    public int PopulationSize { get; }
    public int Generation { get; private set; }
    public TimeSpan Elapsed => TimeSpan.FromTicks(_elapsedTicks);
    public int StagnantGenerations => Generation - _bestGeneration;
    public int BestIndex => _bestIndex;
    public double BestFitness => _minimize ? -_bestScore : _bestScore;
    public double BestViolation => _bestViolation;
    public bool BestIsFeasible => _bestViolation == 0;
    public TGenome Best => _bestStore.View<TGenome>(0);
    public int ArchiveCount => _archiveCount;

    /// <summary>Average of the SHADE scale-factor memory (or the fixed <see cref="DeOptions.ScaleFactor"/>).</summary>
    public double MeanScaleFactor => _adaptiveF ? Mean(_memoryF) : _fixedF;

    /// <summary>Average of the SHADE crossover-rate memory (or the fixed <see cref="DeOptions.CrossoverRate"/>).</summary>
    public double MeanCrossoverRate => _adaptiveCr ? Mean(_memoryCr) : _fixedCr;

    public TGenome this[int index] => _current.View<TGenome>(index);
    public double GetFitness(int index) => _minimize ? -_scores[index] : _scores[index];

    public double GetViolation(int index)
    {
        if (!_constrained)
        {
            _ = _scores[index];
            return 0;
        }
        return _violations[index];
    }

    public ReadOnlySpan<double> Scores => _scores;
    public ReadOnlySpan<double> Violations => _constrained ? _violations : ZeroViolations.Get(_scores.Length);

    public event Action<DifferentialEvolution<TGenome>>? GenerationCompleted;
    public event Action<DifferentialEvolution<TGenome>>? BestImproved;

    public Solution<TGenome> SnapshotBest()
    {
        var record = new byte[_bestStore.RecordSize];
        _bestStore.RecordBytes(0).CopyTo(record);
        return new Solution<TGenome>(record, _shape, BestFitness, _bestViolation);
    }

    /// <summary>Advances the population by one Differential Evolution generation.</summary>
    public void Step()
    {
        long start = Stopwatch.GetTimestamp();

        if (Options.Strategy == DeStrategy.CurrentToPBest1)
        {
            _ranking.Invalidate();
            // Materialize the worst-to-best ranking on the caller thread before parallel trial generation.
            var order = _ranking.Get(_scores, _violations);
            if (_ranked.Length != order.Length) _ranked = new int[order.Length];
            order.CopyTo(_ranked);
        }

        ForRange(0, PopulationSize, _trialRange, ref _ticksPerIndividual);
        SelectAndAdapt();

        Generation++;
        UpdateBest();
        _elapsedTicks += Stopwatch.GetElapsedTime(start).Ticks;

        if (_bestGeneration == Generation) BestImproved?.Invoke(this);
        GenerationCompleted?.Invoke(this);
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

        Span<int> worst = count <= 64 ? stackalloc int[count] : new int[count];
        SelectWorst(worst);

        int first = worst[0];
        TGenome.Copy(genome, _current.ViewUnchecked<TGenome>(first));
        _problem.Repair(_current, first, first + 1, _seed, InjectStream(Generation));
        _problem.Evaluate(_current, _scores, _violations, first, first + 1);
        double score = _scores[first];
        double violation = _constrained ? _violations[first] : 0;
        for (int k = 1; k < count; k++)
        {
            int dst = worst[k];
            _current.CopyToUnchecked<TGenome>(first, _current, dst);
            _scores[dst] = score;
            if (_constrained) _violations[dst] = violation;
        }
        UpdateBest();
    }

    /// <summary>Replaces individual <paramref name="index"/> with <paramref name="genome"/> (repaired and scored).</summary>
    public void Replace(int index, TGenome genome)
    {
        if ((uint)index >= (uint)PopulationSize)
            throw new ArgumentOutOfRangeException(nameof(index), index, $"Must be in [0, {PopulationSize}).");
        TGenome.Copy(genome, _current.ViewUnchecked<TGenome>(index));
        _problem.Repair(_current, index, index + 1, _seed, InjectStream(Generation));
        _problem.Evaluate(_current, _scores, _violations, index, index + 1);
        UpdateBest();
    }

    private StopReason RunCore(int generations, Func<DifferentialEvolution<TGenome>, bool>? stop, CancellationToken cancellationToken)
    {
        for (int i = 0; ; i++)
        {
            if (stop is not null && stop(this)) return StopReason.Condition;
            if (cancellationToken.IsCancellationRequested) return StopReason.Canceled;
            if (OutOfTime()) return StopReason.MaxDuration;
            if (i >= generations) return StopReason.MaxGenerations;
            Step();
        }
    }

    private bool OutOfTime() => Options.MaxDuration is TimeSpan max && _elapsedTicks >= max.Ticks;

    private void ForRange(int start, int end, Action<int, int> body, ref double ticksPerIndividual)
    {
        int count = end - start;
        if (count <= 0) return;
        if (_runner is null)
        {
            body(start, end);
            return;
        }
        int chunkSize = GeneticAlgorithm<TGenome>.ChunkSize(count, _runner.Degree, ticksPerIndividual);
        long busy = _runner.Run(start, end, chunkSize, body);
        ticksPerIndividual = Math.Max((double)busy / count, double.Epsilon);
    }

    private void InitRange(int start, int end)
    {
        _problem.Randomize(_current, start, end, _seed, RandomizeStream);
        _problem.Initialize(_current, start, end, _seed, InitializeStream);
        _problem.Repair(_current, start, end, _seed, RepairStream(0));
        _problem.Evaluate(_current, _scores, _violations, start, end);
    }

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
        int maxAdaptiveP = Math.Max(2, (int)Math.Round(0.2 * n));
        int bestIndex = _bestIndex;
        int[] ranked = _ranked;

        PopulationStorage current = _current, trial = _trial;
        PopulationStorage? archive = _archive;
        ulong streamKey = Rng.StreamKey(_seed, (ulong)Generation);

        for (int i = start; i < end; i++)
        {
            var rng = Rng.FromStreamKey(streamKey, (ulong)i);

            float f, cr;
            if (adaptiveF || adaptiveCr)
            {
                int slot = rng.NextInt(memLen);
                if (adaptiveF)
                {
                    double mF = _memoryF[slot];
                    double drawn;
                    int tries = 0;
                    do
                    {
                        double u = ((rng.NextUInt64() >> 11) + 0.5) * (1.0 / (1UL << 53));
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

                if (adaptiveCr)
                {
                    cr = (float)Math.Clamp(_memoryCr[slot] + 0.1 * rng.NextGaussian(), 0.0, 1.0);
                }
                else
                {
                    cr = fixedCr;
                }
            }
            else
            {
                f = fixedF;
                cr = fixedCr;
            }

            _trialF[i] = f;
            _trialCr[i] = cr;

            int baseIdx, r1, r2;
            switch (strategy)
            {
                case DeStrategy.CurrentToPBest1:
                {
                    int pCount = fixedPCount > 0 ? fixedPCount : 2 + rng.NextInt(maxAdaptiveP - 1);
                    baseIdx = ranked[n - 1 - rng.NextInt(pCount)];
                    r1 = PickDistinct1(n, i, ref rng);
                    r2 = PickDistinct2(totalPool, i, r1, ref rng);
                    break;
                }
                case DeStrategy.Rand1:
                    baseIdx = PickDistinct1(n, i, ref rng);
                    r1 = PickDistinct2(n, i, baseIdx, ref rng);
                    r2 = PickDistinct3(totalPool, i, baseIdx, r1, ref rng);
                    break;
                default: // Best1 or CurrentToBest1
                    baseIdx = bestIndex;
                    r1 = PickDistinct1(n, i, ref rng);
                    r2 = PickDistinct2(totalPool, i, r1, ref rng);
                    break;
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

        _problem.Repair(trial, start, end, _seed, RepairStream(Generation + 1));
        _problem.Evaluate(trial, _trialScores, _trialViolations, start, end);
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
        var archiveRng = new Rng(_seed, ArchiveStream, (ulong)Generation);

        for (int i = 0; i < n; i++)
        {
            double cs = _scores[i], ts = _trialScores[i];
            double cv = constrained ? _violations[i] : 0.0;
            double tv = constrained ? _trialViolations[i] : 0.0;

            bool accept = tv != cv ? tv < cv : ts >= cs;
            if (!accept) continue;

            bool strictlyBetter = tv != cv ? tv < cv : ts > cs;
            if (strictlyBetter)
            {
                if (_archiveCapacity > 0)
                {
                    int slot = _archiveCount < _archiveCapacity
                        ? _archiveCount++
                        : archiveRng.NextInt(_archiveCapacity);
                    _current.CopyToUnchecked<TGenome>(i, _archive!, slot);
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

            _trial.CopyToUnchecked<TGenome>(i, _current, i);
            _scores[i] = ts;
            if (constrained) _violations[i] = tv;
        }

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

    private void UpdateBest()
    {
        int best = 0;
        double bestScore = _scores[0];
        if (!_constrained)
        {
            for (int i = 1; i < _scores.Length; i++)
            {
                if (_scores[i] > bestScore)
                {
                    bestScore = _scores[i];
                    best = i;
                }
            }
            _bestIndex = best;
            if (!_hasBest || bestScore > _bestScore)
            {
                _current.CopyToUnchecked<TGenome>(best, _bestStore, 0);
                (_bestScore, _bestViolation, _hasBest, _bestGeneration) = (bestScore, 0.0, true, Generation);
            }
            return;
        }

        double bestViolation = _violations[0];
        for (int i = 1; i < _scores.Length; i++)
        {
            double v = _violations[i], s = _scores[i];
            if (v != bestViolation ? v < bestViolation : s > bestScore)
            {
                best = i;
                bestScore = s;
                bestViolation = v;
            }
        }
        _bestIndex = best;
        if (!_hasBest || (bestViolation != _bestViolation ? bestViolation < _bestViolation : bestScore > _bestScore))
        {
            _current.CopyToUnchecked<TGenome>(best, _bestStore, 0);
            (_bestScore, _bestViolation, _hasBest, _bestGeneration) = (bestScore, bestViolation, true, Generation);
        }
    }

    private void SelectWorst(Span<int> worst)
    {
        int count = worst.Length;
        for (int k = 0; k < count; k++) worst[k] = k;
        int bestInWorst = BestOf(worst);
        for (int i = count; i < PopulationSize; i++)
        {
            if (!IsWorse(i, worst[bestInWorst])) continue;
            worst[bestInWorst] = i;
            bestInWorst = BestOf(worst);
        }
    }

    private int BestOf(ReadOnlySpan<int> candidates)
    {
        int best = 0;
        for (int k = 1; k < candidates.Length; k++)
            if (IsBetter(candidates[k], candidates[best])) best = k;
        return best;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool IsBetter(int a, int b)
    {
        if (!_constrained) return _scores[a] != _scores[b] ? _scores[a] > _scores[b] : a < b;
        double va = _violations[a], vb = _violations[b];
        if (va != vb) return va < vb;
        return _scores[a] != _scores[b] ? _scores[a] > _scores[b] : a < b;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool IsWorse(int a, int b) => IsBetter(b, a);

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
