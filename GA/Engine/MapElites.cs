namespace GA;

/// <summary>
/// Quality-Diversity (MAP-Elites, Mouret &amp; Clune 2015) illumination engine for
/// <see cref="IQualityDiversityProblem{TGenome}"/> problems.
/// </summary>
/// <remarks>
/// Partitions a multi-dimensional behavioral descriptor space into a regular grid of niches and keeps the highest-fitness
/// (respecting Deb's feasibility rules when constrained) elite discovered in every cell. Each <see cref="Step"/> breeds a
/// batch of <see cref="BatchSize"/> offspring from uniformly sampled archive elites in parallel, repairs and evaluates
/// them, and inserts improvements into the archive in deterministic batch order. Seeded runs are bit-identical
/// sequentially and in parallel, and a steady-state serial step allocates nothing.
/// </remarks>
public sealed class MapElites<TGenome> : IEvolutionEngine, IEngineLoop
    where TGenome : IGenome<TGenome>, allows ref struct
{
    private readonly IQualityDiversityProblem<TGenome> _problem;
    private readonly GenomeShape? _shape;
    private readonly bool _minimize;
    private readonly bool _constrained;
    private readonly int _descriptorCount;
    private readonly DescriptorAxis[] _descriptors;
    private readonly double[] _mins;
    private readonly double[] _maxs;
    private readonly double[] _invWidths;
    private readonly int[] _bins;
    private readonly int[] _strides;
    private readonly bool _clampDescriptors;
    private readonly MapElitesSelection _selection;
    private readonly float _feasibleSelectionProbability;
    private readonly float _lineVariation;
    private readonly int _geneCount;
    private readonly ulong _seed;
    private readonly int _defaultMaxGenerations;
    private readonly IRate _rate;
    private float _mutationRate;
    private GeometricSkip _mutationSkip;
    private readonly ParallelChunkRunner? _runner;
    private readonly Action<int, int> _breedRange;
    private readonly Action<int, int> _fallbackRange;

    // Archive storage (size = CellCount)
    private readonly PopulationStorage _archive;
    private readonly bool[] _occupied;
    private readonly bool[] _feasible;
    private readonly double[] _scores;
    private readonly double[] _violations;
    private readonly double[] _archiveDescriptors;
    private readonly int[] _filledCells;
    private readonly int[] _feasibleCells;
    private int _filledCount;
    private int _feasibleCount;

    // Curiosity selection buffers (allocated only when Selection == Curiosity)
    private readonly float[] _curiosity;
    private readonly double[] _curiosityCdf;
    private readonly int[] _batchParentA;
    private readonly int[] _batchParentB;
    private double _curiosityTotal;

    // Updated-cells log for the most recent Step (length = BatchSize)
    private readonly int[] _updatedCells;
    private int _updatedCount;

    // Offspring batch storage (size = BatchSize)
    private readonly PopulationStorage _batch;
    private readonly double[] _batchScores;
    private readonly double[] _batchDescriptors;
    private readonly double[] _batchViolations;

    // Single-slot scratch for zero-allocation Inject
    private readonly PopulationStorage _injectStore;
    private readonly double[] _injectScore = new double[1];
    private readonly double[] _injectDescriptor;
    private readonly double[] _injectViolation;
    private int _injectCount;

    // Reusable scratch for zero-allocation GetStats
    private double[]? _statsScratch;

    // Best-ever individual
    private readonly PopulationStorage _bestStore;
    private int _bestCellIndex = -1;
    private double _bestScore;
    private double _bestViolation;
    private bool _hasBest;
    private int _bestGeneration;
    private int _lastArchiveChangeGeneration;
    private long _elapsedTicks;
    private double _ticksPerIndividual;

    /// <summary>Creates a MAP-Elites engine, adjusting default <see cref="MapElitesOptions"/>.</summary>
    public MapElites(IQualityDiversityProblem<TGenome> problem, Func<MapElitesOptions, MapElitesOptions> configure)
        : this(problem, Configure(problem, configure))
    {
    }

    private static MapElitesOptions Configure(IQualityDiversityProblem<TGenome> problem, Func<MapElitesOptions, MapElitesOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(problem);
        ArgumentNullException.ThrowIfNull(configure);
        return configure(new MapElitesOptions())
            ?? throw new ArgumentException("The configure delegate returned null.", nameof(configure));
    }

    /// <summary>Creates a MAP-Elites engine for <paramref name="problem"/>.</summary>
    public MapElites(IQualityDiversityProblem<TGenome> problem, MapElitesOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(problem);
        Options = options ?? new MapElitesOptions();

        int d = problem.DescriptorCount;
        ArgumentOutOfRangeException.ThrowIfLessThan(d, 1, nameof(problem.DescriptorCount));
        var axesSpan = problem.Descriptors;
        if (axesSpan.Length != d)
            throw new ArgumentException($"Problem reported {d} descriptors, but Descriptors has length {axesSpan.Length}.", nameof(problem));

        if (Options.Bins is { } overrideBins && overrideBins.Length != d)
            throw new ArgumentException($"Options.Bins has length {overrideBins.Length}, but problem has {d} descriptors.", nameof(MapElitesOptions.Bins));
        if (Options.DescriptorBounds is { } overrideBounds && overrideBounds.Length != d)
            throw new ArgumentException($"Options.DescriptorBounds has length {overrideBounds.Length}, but problem has {d} descriptors.", nameof(MapElitesOptions.DescriptorBounds));

        if (Options.Selection is not (MapElitesSelection.Uniform or MapElitesSelection.FeasiblePriority or MapElitesSelection.Curiosity))
            throw new ArgumentOutOfRangeException(nameof(MapElitesOptions.Selection), Options.Selection, "Unknown MAP-Elites parent selection mode.");
        EngineHelpers.ThrowIfNotProbability(Options.FeasibleSelectionProbability, nameof(MapElitesOptions.FeasibleSelectionProbability));
        if (Options.LineVariation is float lv && !(lv > 0f && lv <= 2f))
            throw new ArgumentOutOfRangeException(nameof(MapElitesOptions.LineVariation), lv, "Must be in (0, 2].");
        EngineHelpers.ThrowIfNotProbability(Options.CrossoverRate, nameof(MapElitesOptions.CrossoverRate));
        if (Options.MaxGenerations is int maxGen)
            ArgumentOutOfRangeException.ThrowIfNegative(maxGen, nameof(MapElitesOptions.MaxGenerations));
        if (Options.MaxDuration is TimeSpan maxDur)
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(maxDur, TimeSpan.Zero, nameof(MapElitesOptions.MaxDuration));
        if (Options.MaxDegreeOfParallelism is int maxDeg)
            ArgumentOutOfRangeException.ThrowIfLessThan(maxDeg, 1, nameof(MapElitesOptions.MaxDegreeOfParallelism));

        _descriptors = new DescriptorAxis[d];
        _mins = new double[d];
        _maxs = new double[d];
        _invWidths = new double[d];
        _bins = new int[d];
        _strides = new int[d];

        long totalCells = 1;
        for (int i = 0; i < d; i++)
        {
            var src = axesSpan[i];
            int bins = Options.Bins is not null ? Options.Bins[i] : src.Bins;
            ArgumentOutOfRangeException.ThrowIfLessThan(bins, 1, nameof(MapElitesOptions.Bins));
            (double min, double max) = Options.DescriptorBounds is not null ? Options.DescriptorBounds[i] : (src.Min, src.Max);
            var axis = new DescriptorAxis(src.Name, min, max, bins);
            _descriptors[i] = axis;
            _mins[i] = axis.Min;
            _maxs[i] = axis.Max;
            double width = axis.Max - axis.Min;
            double scale = double.IsFinite(width) ? bins / width : 0.0;
            _invWidths[i] = double.IsNormal(scale) ? scale : 0.0;
            _bins[i] = bins;
            totalCells *= bins;
            if (totalCells > int.MaxValue / 2)
                throw new ArgumentOutOfRangeException(nameof(MapElitesOptions.Bins), "Total archive cell count is too large.");
        }

        int stride = 1;
        for (int i = d - 1; i >= 0; i--)
        {
            _strides[i] = stride;
            stride *= _bins[i];
        }

        _problem = problem;
        _minimize = problem.Goal == Goal.Minimize;
        _constrained = problem.HasConstraints;
        _descriptorCount = d;
        _clampDescriptors = Options.ClampDescriptors;
        _selection = Options.Selection;
        _feasibleSelectionProbability = Options.FeasibleSelectionProbability;
        _lineVariation = Options.LineVariation ?? 0f;
        _seed = Options.Seed ?? (ulong)Random.Shared.NextInt64();
        CellCount = (int)totalCells;

        if (TGenome.IsSized)
        {
            _shape = problem.CreateShape();
            PopulationStorage.CheckShape<TGenome>(_shape);
        }

        var gaDefaults = problem.CreateOptions()
            ?? throw new InvalidOperationException("CreateOptions returned null.");

        int batchSize = Options.BatchSize ?? Math.Max(16, gaDefaults.PopulationSize);
        ArgumentOutOfRangeException.ThrowIfLessThan(batchSize, 1, nameof(MapElitesOptions.BatchSize));
        BatchSize = batchSize;

        int initialCount = Options.InitialPopulationSize ?? checked(batchSize * 2);
        ArgumentOutOfRangeException.ThrowIfLessThan(initialCount, 1, nameof(MapElitesOptions.InitialPopulationSize));

        _defaultMaxGenerations = Options.MaxGenerations ?? gaDefaults.MaxGenerations;
        _geneCount = _shape?.GeneCount ?? TGenome.GeneCount;
        _rate = EngineHelpers.ResolveMutationRate<TGenome>(Options.MutationRate, gaDefaults.MutationRate, _shape, _geneCount);
        _mutationRate = float.NaN;
        UpdateMutationRate();

        _archive = PopulationStorage.For<TGenome>(CellCount, _shape);
        _occupied = new bool[CellCount];
        _feasible = new bool[CellCount];
        _scores = new double[CellCount];
        _violations = _constrained ? new double[CellCount] : [];
        _archiveDescriptors = new double[CellCount * d];
        _filledCells = new int[CellCount];
        _feasibleCells = new int[CellCount];

        bool curiosity = _selection == MapElitesSelection.Curiosity;
        _curiosity = curiosity ? new float[CellCount] : [];
        _curiosityCdf = curiosity ? new double[CellCount] : [];
        _batchParentA = curiosity ? new int[batchSize] : [];
        _batchParentB = curiosity ? new int[batchSize] : [];
        _updatedCells = new int[batchSize];

        _batch = PopulationStorage.For<TGenome>(batchSize, _shape);
        _batchScores = new double[batchSize];
        _batchDescriptors = new double[batchSize * d];
        _batchViolations = _constrained ? new double[batchSize] : [];

        _injectStore = PopulationStorage.For<TGenome>(1, _shape);
        _injectDescriptor = new double[d];
        _injectViolation = _constrained ? new double[1] : [];

        _bestStore = PopulationStorage.For<TGenome>(1, _shape);
        _runner = EngineHelpers.CreateRunner(Options.Parallel, Options.MaxDegreeOfParallelism);

        _breedRange = BreedRange;
        _fallbackRange = FallbackRange;

        long start = Stopwatch.GetTimestamp();
        InitializeArchive(initialCount);
        _elapsedTicks = Stopwatch.GetElapsedTime(start).Ticks;
    }

    public MapElitesOptions Options { get; }
    public IQualityDiversityProblem<TGenome> Problem => _problem;
    public GenomeShape? Shape => _shape;
    public int DescriptorCount => _descriptorCount;
    public ReadOnlySpan<DescriptorAxis> Descriptors => _descriptors;
    public int CellCount { get; }
    public int FilledCells => _filledCount;
    public int FeasibleCells => _feasibleCount;
    public double Coverage => (double)_filledCount / CellCount;
    public double FeasibleCoverage => (double)_feasibleCount / CellCount;
    public int BatchSize { get; }
    public int Generation { get; private set; }
    public long Evaluations { get; private set; }
    public TimeSpan Elapsed => TimeSpan.FromTicks(_elapsedTicks);
    public float MutationRate => _mutationRate;

    /// <summary>Generations since the archive last gained a new cell or improved any elite.</summary>
    public int StagnantGenerations => Generation - _lastArchiveChangeGeneration;

    /// <summary>Flat indices of all currently occupied archive cells.</summary>
    public ReadOnlySpan<int> FilledCellIndices => _filledCells.AsSpan(0, _filledCount);

    /// <summary>Flat indices of all currently feasible occupied archive cells.</summary>
    public ReadOnlySpan<int> FeasibleCellIndices => _feasibleCells.AsSpan(0, _feasibleCount);

    /// <summary>Flat indices of cells discovered or improved during the most recent <see cref="Step"/>.</summary>
    public ReadOnlySpan<int> LastUpdatedCells => _updatedCells.AsSpan(0, _updatedCount);

    /// <summary>Summary fitness and feasibility statistics across all currently occupied archive cells.</summary>
    public PopulationStats GetStats()
        => PopulationStatsCalculator.ComputeIndexed(FilledCellIndices, _scores, _violations, _minimize, _constrained, ref _statsScratch);

    public bool HasBest => _hasBest;
    public int BestCellIndex => _bestCellIndex;
    public double BestFitness => _hasBest ? (_minimize ? -_bestScore : _bestScore) : double.NaN;
    public double BestViolation => _hasBest ? _bestViolation : double.PositiveInfinity;
    public bool BestIsFeasible => _hasBest && _bestViolation == 0.0;

    public TGenome Best => _hasBest
        ? _bestStore.View<TGenome>(0)
        : throw new InvalidOperationException("The archive is empty.");

    /// <summary>Sum of canonical (higher-is-better) finite fitness scores across all feasible occupied cells. Zero allocations.</summary>
    public double QdScore => ComputeQdScore(0.0);

    /// <summary>
    /// Sum of <c>(canonicalScore + offset)</c> across all feasible occupied cells with finite fitness. Use a positive
    /// <paramref name="offset"/> when canonical scores can be negative (e.g. minimized objectives) so every cell
    /// contributes positively to the QD-Score. Zero allocations.
    /// </summary>
    public double ComputeQdScore(double offset = 0.0)
    {
        if (!double.IsFinite(offset))
            throw new ArgumentOutOfRangeException(nameof(offset), offset, "Offset must be finite.");
        double sum = 0.0;
        for (int k = 0; k < _filledCount; k++)
        {
            int cell = _filledCells[k];
            if (_constrained && _violations[cell] > 0.0) continue;
            double s = _scores[cell];
            if (double.IsFinite(s)) sum += s + offset;
        }
        return sum;
    }

    public event Action<MapElites<TGenome>>? GenerationCompleted;
    public event Action<MapElites<TGenome>>? BestImproved;
    public event Action<MapElites<TGenome>>? ArchiveChanged;

    /// <summary>Converts multi-dimensional bin coordinates to a flat cell index.</summary>
    public int GetCellIndex(ReadOnlySpan<int> coordinates)
    {
        if (coordinates.Length != _descriptorCount)
            throw new ArgumentException($"Expected {_descriptorCount} coordinates, got {coordinates.Length}.", nameof(coordinates));
        int cell = 0;
        for (int d = 0; d < _descriptorCount; d++)
        {
            int b = coordinates[d];
            if ((uint)b >= (uint)_bins[d])
                throw new ArgumentOutOfRangeException(nameof(coordinates), b, $"Coordinate {d} must be in [0, {_bins[d]}).");
            cell += b * _strides[d];
        }
        return cell;
    }

    /// <summary>Converts a flat cell index back to multi-dimensional bin coordinates.</summary>
    public void GetCoordinates(int cellIndex, Span<int> destination)
    {
        CheckCellIndex(cellIndex);
        if (destination.Length < _descriptorCount)
            throw new ArgumentException($"Destination must have length at least {_descriptorCount}.", nameof(destination));
        int rem = cellIndex;
        for (int d = 0; d < _descriptorCount; d++)
        {
            int stride = _strides[d];
            destination[d] = rem / stride;
            rem %= stride;
        }
    }

    /// <summary>
    /// Maps continuous behavioral descriptors to a flat cell index, or <c>-1</c> when any descriptor is NaN (or outside
    /// <c>[Min, Max]</c> when <see cref="MapElitesOptions.ClampDescriptors"/> is false).
    /// </summary>
    public int LocateCell(ReadOnlySpan<double> descriptors)
    {
        if (descriptors.Length != _descriptorCount)
            throw new ArgumentException($"Expected {_descriptorCount} descriptors, got {descriptors.Length}.", nameof(descriptors));
        int cell = 0;
        for (int d = 0; d < _descriptorCount; d++)
        {
            double v = descriptors[d];
            if (double.IsNaN(v)) return -1;
            double min = _mins[d], max = _maxs[d];
            if (!_clampDescriptors && (v < min || v > max)) return -1;
            int bins = _bins[d];
            int bin;
            if (v <= min) bin = 0;
            else if (v >= max) bin = bins - 1;
            else
            {
                double scale = _invWidths[d];
                double scaled = scale > 0.0
                    ? (v - min) * scale
                    : ((v * 0.5 - min * 0.5) / (max * 0.5 - min * 0.5)) * bins;
                bin = (int)scaled;
                if ((uint)bin >= (uint)bins) bin = scaled >= bins ? bins - 1 : 0;
            }
            cell += bin * _strides[d];
        }
        return cell;
    }

    public bool IsOccupied(int cellIndex)
    {
        CheckCellIndex(cellIndex);
        return _occupied[cellIndex];
    }

    public bool IsOccupied(ReadOnlySpan<int> coordinates) => _occupied[GetCellIndex(coordinates)];

    public TGenome GetElite(int cellIndex)
    {
        CheckOccupied(cellIndex);
        return _archive.View<TGenome>(cellIndex);
    }

    public double GetFitness(int cellIndex)
    {
        CheckOccupied(cellIndex);
        return _minimize ? -_scores[cellIndex] : _scores[cellIndex];
    }

    public double GetViolation(int cellIndex)
    {
        CheckOccupied(cellIndex);
        return _constrained ? _violations[cellIndex] : 0.0;
    }

    public ReadOnlySpan<double> GetDescriptors(int cellIndex)
    {
        CheckOccupied(cellIndex);
        return _archiveDescriptors.AsSpan(cellIndex * _descriptorCount, _descriptorCount);
    }

    public EliteSolution<TGenome> SnapshotCell(int cellIndex)
    {
        CheckOccupied(cellIndex);
        var record = _archive.CopyRecordBytes(cellIndex);
        var desc = new double[_descriptorCount];
        _archiveDescriptors.AsSpan(cellIndex * _descriptorCount, _descriptorCount).CopyTo(desc);
        return new EliteSolution<TGenome>(record, _shape, GetFitness(cellIndex), GetViolation(cellIndex), cellIndex, desc);
    }

    public EliteSolution<TGenome> SnapshotBest()
    {
        if (!_hasBest) throw new InvalidOperationException("The archive is empty.");
        return SnapshotCell(_bestCellIndex);
    }

    public EliteSolution<TGenome>[] SnapshotArchive()
    {
        var result = new EliteSolution<TGenome>[_filledCount];
        for (int k = 0; k < _filledCount; k++)
            result[k] = SnapshotCell(_filledCells[k]);
        return result;
    }

    /// <summary>
    /// Repairs, evaluates, and attempts to insert <paramref name="genome"/> into its behavioral cell. Returns true if
    /// it filled an empty cell or replaced a worse elite. Zero allocations.
    /// </summary>
    public bool Inject(TGenome genome)
    {
        long start = Stopwatch.GetTimestamp();
        TGenome.Copy(genome, _injectStore.ViewUnchecked<TGenome>(0));
        ulong injectStream = RngStreams.Inject(Generation, _injectCount++);
        try { _problem.Repair(_injectStore, 0, 1, _seed, injectStream); }
        catch (Exception ex) when (ex is not EvaluationException and not OperationCanceledException)
        { EvaluationErrors.ThrowSingle<TGenome>(EngineNames.MapElites, "Repair", Generation, -1, _seed, _injectStore, 0, ex); }
        try { _problem.Evaluate(_injectStore, _injectScore, _injectDescriptor, _injectViolation, 0, 1); }
        catch (Exception ex) when (ex is not EvaluationException and not OperationCanceledException)
        { EvaluationErrors.ThrowSingle<TGenome>(EngineNames.MapElites, "Evaluate", Generation, -1, _seed, _injectStore, 0, ex); }
        Evaluations++;
        bool accepted = TryInsert(_injectStore, 0, _injectScore[0], _injectDescriptor, _constrained ? _injectViolation[0] : 0.0, Generation) >= 0;
        if (accepted) _lastArchiveChangeGeneration = Generation;
        _elapsedTicks += Stopwatch.GetElapsedTime(start).Ticks;
        return accepted;
    }

    /// <summary>Advances the archive by one batch of <see cref="BatchSize"/> offspring.</summary>
    public void Step()
    {
        long start = Stopwatch.GetTimestamp();
        UpdateMutationRate();

        bool curiosity = _selection == MapElitesSelection.Curiosity && _filledCount > 0;
        if (curiosity) BuildCuriosityCdf();

        ForRange(0, BatchSize, _filledCount > 0 ? _breedRange : _fallbackRange, ref _ticksPerIndividual);

        _updatedCount = 0;
        int d = _descriptorCount;
        int nextGeneration = Generation + 1;
        for (int i = 0; i < BatchSize; i++)
        {
            double v = _constrained ? _batchViolations[i] : 0.0;
            int insertedCell = TryInsert(_batch, i, _batchScores[i], _batchDescriptors.AsSpan(i * d, d), v, nextGeneration);
            if (insertedCell >= 0)
            {
                _updatedCells[_updatedCount++] = insertedCell;
                if (curiosity)
                {
                    _curiosity[_batchParentA[i]] += 1.0f;
                    int pb = _batchParentB[i];
                    if (pb >= 0) _curiosity[pb] += 1.0f;
                }
            }
            else if (curiosity)
            {
                int pa = _batchParentA[i];
                _curiosity[pa] = MathF.Max(0.0f, _curiosity[pa] - 0.5f);
                int pb = _batchParentB[i];
                if (pb >= 0) _curiosity[pb] = MathF.Max(0.0f, _curiosity[pb] - 0.5f);
            }
        }

        Generation++;
        Evaluations += BatchSize;
        if (_updatedCount > 0) _lastArchiveChangeGeneration = Generation;
        _elapsedTicks += Stopwatch.GetElapsedTime(start).Ticks;

        if (_hasBest && _bestGeneration == Generation) BestImproved?.Invoke(this);
        if (_updatedCount > 0) ArchiveChanged?.Invoke(this);
        GenerationCompleted?.Invoke(this);
    }

    public StopReason Run(CancellationToken cancellationToken = default) => Run(_defaultMaxGenerations, cancellationToken);

    public StopReason Run(Func<MapElites<TGenome>, bool> stop, CancellationToken cancellationToken = default)
        => Run(_defaultMaxGenerations, stop, cancellationToken);

    public StopReason Run(int generations, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(generations);
        return RunCore(generations, null, cancellationToken);
    }

    public StopReason Run(int maxGenerations, Func<MapElites<TGenome>, bool> stop, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxGenerations);
        ArgumentNullException.ThrowIfNull(stop);
        return RunCore(maxGenerations, stop, cancellationToken);
    }

    TimeSpan? IEngineLoop.MaxDuration => Options.MaxDuration;
    long IEngineLoop.ElapsedTicks => _elapsedTicks;

    private StopReason RunCore(int generations, Func<MapElites<TGenome>, bool>? stop, CancellationToken cancellationToken)
        => EngineHelpers.Run(this, generations, stop, cancellationToken);

    private void UpdateMutationRate()
        => EngineHelpers.UpdateMutationRate(_rate, new RateContext(Generation, _defaultMaxGenerations, StagnantGenerations, _geneCount),
            nameof(MapElitesOptions.MutationRate), ref _mutationRate, ref _mutationSkip);

    private void InitializeArchive(int initialCount)
    {
        int d = _descriptorCount;
        bool reuseBatch = initialCount <= BatchSize;
        PopulationStorage storage = reuseBatch ? _batch : PopulationStorage.For<TGenome>(initialCount, _shape);
        double[] scores = reuseBatch ? _batchScores : new double[initialCount];
        double[] descriptors = reuseBatch ? _batchDescriptors : new double[initialCount * d];
        double[] violations = !_constrained ? [] : reuseBatch ? _batchViolations : new double[initialCount];

        ForRange(0, initialCount, (start, end) =>
        {
            try { _problem.Randomize(storage, start, end, _seed, RngStreams.Randomize); }
            catch (Exception ex) when (ex is not EvaluationException and not OperationCanceledException)
            { EvaluationErrors.ThrowRandomize(_problem, storage, start, end, _seed, RngStreams.Randomize, EngineNames.MapElites, 0, ex); }

            try { _problem.Initialize(storage, start, end, _seed, RngStreams.Initialize); }
            catch (Exception ex) when (ex is not EvaluationException and not OperationCanceledException)
            { EvaluationErrors.ThrowInitialize(_problem, storage, start, end, _seed, RngStreams.Initialize, EngineNames.MapElites, 0, ex); }

            try { _problem.Repair(storage, start, end, _seed, RngStreams.Repair(0)); }
            catch (Exception ex) when (ex is not EvaluationException and not OperationCanceledException)
            { EvaluationErrors.ThrowRepair(_problem, storage, start, end, _seed, RngStreams.Repair(0), EngineNames.MapElites, 0, ex); }

            try { _problem.Evaluate(storage, scores, descriptors, violations, start, end); }
            catch (Exception ex) when (ex is not EvaluationException and not OperationCanceledException)
            { EvaluationErrors.ThrowEvaluate(_problem, storage, scores, descriptors, violations, start, end, EngineNames.MapElites, 0, _seed, ex); }
        }, ref _ticksPerIndividual);

        for (int i = 0; i < initialCount; i++)
        {
            double v = _constrained ? violations[i] : 0.0;
            TryInsert(storage, i, scores[i], descriptors.AsSpan(i * d, d), v, targetGeneration: 0);
        }

        Evaluations = initialCount;
        _lastArchiveChangeGeneration = 0;
    }

    private void ForRange(int start, int end, Action<int, int> body, ref double ticksPerIndividual)
        => EngineHelpers.ForRange(_runner, start, end, body, ref ticksPerIndividual);

    private void BuildCuriosityCdf()
    {
        double total = 0.0;
        int n = _filledCount;
        int[] filled = _filledCells;
        float[] curiosity = _curiosity;
        double[] cdf = _curiosityCdf;
        for (int k = 0; k < n; k++)
        {
            total += 1.0 + curiosity[filled[k]];
            cdf[k] = total;
        }
        _curiosityTotal = total;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int SampleCuriosityIndex(ref Rng r)
    {
        double target = r.NextDouble() * _curiosityTotal;
        int lo = 0, hi = _filledCount - 1;
        double[] cdf = _curiosityCdf;
        while (lo < hi)
        {
            int mid = (lo + hi) >> 1;
            if (cdf[mid] <= target) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }

    private void BreedRange(int start, int end)
    {
        if (start >= end) return;
        int filled = _filledCount;
        int[] cells = _filledCells;
        float crossoverRate = Options.CrossoverRate;
        float lineVariation = _lineVariation;
        bool recordParents = _selection == MapElitesSelection.Curiosity;
        bool problemCrossover = _problem.HasProblemCrossover;
        bool replaceMutation = _problem.ReplaceGenomeMutation;
        PopulationStorage archive = _archive, batch = _batch;
        GeometricSkip mutationSkip = _mutationSkip;
        ulong streamKey = Rng.StreamKey(_seed, (ulong)Generation);

        int nextGeneration = Generation + 1;
        var nextRng = Rng.FromStreamKey(streamKey, (ulong)start);
        PrepareBreed(filled, cells, crossoverRate, ref nextRng, out int nextCellA, out int nextCellB);
        int crossoverIndex = -1;
        try
        {
            for (int i = start; i < end; i++)
            {
                var rng = nextRng;
                int cellA = nextCellA, cellB = nextCellB;
                if (recordParents)
                {
                    _batchParentA[i] = cellA;
                    _batchParentB[i] = cellB;
                }
                if (i + 1 < end)
                {
                    nextRng = Rng.FromStreamKey(streamKey, (ulong)(i + 1));
                    PrepareBreed(filled, cells, crossoverRate, ref nextRng, out nextCellA, out nextCellB);
                    archive.Prefetch<TGenome>(nextCellA);
                    if (nextCellB >= 0) archive.Prefetch<TGenome>(nextCellB);
                }

                TGenome child = batch.ViewUnchecked<TGenome>(i);
                if (cellB >= 0)
                {
                    if (lineVariation > 0f)
                    {
                        double z = rng.NextGaussian() * lineVariation;
                        float scale = (float)Math.Min(2.0, Math.Abs(z));
                        if (scale > 1e-6f)
                        {
                            int d1 = z >= 0.0 ? cellB : cellA;
                            int d2 = z >= 0.0 ? cellA : cellB;
                            TGenome aView = archive.ViewUnchecked<TGenome>(cellA);
                            TGenome.DifferentialRecombine(aView, aView, archive.ViewUnchecked<TGenome>(d1), archive.ViewUnchecked<TGenome>(d2),
                                child, scale, 1.0f, currentToBase: false, ref rng);
                        }
                        else
                        {
                            archive.CopyToUnchecked<TGenome>(cellA, batch, i);
                        }
                    }
                    else if (problemCrossover)
                    {
                        crossoverIndex = i;
                        _problem.Crossover(archive, cellA, cellB, batch, i, ref rng);
                        crossoverIndex = -1;
                    }
                    else
                    {
                        TGenome.Crossover(archive.ViewUnchecked<TGenome>(cellA), archive.ViewUnchecked<TGenome>(cellB), child, ref rng);
                    }
                }
                else
                {
                    archive.CopyToUnchecked<TGenome>(cellA, batch, i);
                }

                if (!replaceMutation)
                    TGenome.Mutate(child, mutationSkip, ref rng);
            }
        }
        catch (Exception ex) when (crossoverIndex >= 0 && ex is not EvaluationException and not OperationCanceledException)
        {
            EvaluationErrors.ThrowSingle<TGenome>(EngineNames.MapElites, "Crossover", nextGeneration, crossoverIndex, _seed, batch, crossoverIndex, ex);
        }

        if (_problem.HasProblemMutation)
        {
            ulong mutStream = RngStreams.ProblemMutate(nextGeneration);
            try { _problem.Mutate(batch, start, end, _mutationRate, _seed, mutStream); }
            catch (Exception ex) when (ex is not EvaluationException and not OperationCanceledException)
            { EvaluationErrors.ThrowMutate(_problem, batch, start, end, _mutationRate, _seed, mutStream, EngineNames.MapElites, nextGeneration, ex); }
        }
        ulong repairStream = RngStreams.Repair(nextGeneration);
        try { _problem.Repair(batch, start, end, _seed, repairStream); }
        catch (Exception ex) when (ex is not EvaluationException and not OperationCanceledException)
        { EvaluationErrors.ThrowRepair(_problem, batch, start, end, _seed, repairStream, EngineNames.MapElites, nextGeneration, ex); }
        try { _problem.Evaluate(batch, _batchScores, _batchDescriptors, _batchViolations, start, end); }
        catch (Exception ex) when (ex is not EvaluationException and not OperationCanceledException)
        { EvaluationErrors.ThrowEvaluate(_problem, batch, _batchScores, _batchDescriptors, _batchViolations, start, end, EngineNames.MapElites, nextGeneration, _seed, ex); }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void PrepareBreed(int filled, int[] cells, float crossoverRate, ref Rng rng, out int cellA, out int cellB)
    {
        Rng r = rng;
        if (_selection == MapElitesSelection.FeasiblePriority && _feasibleCount > 0 && r.NextFloat() < _feasibleSelectionProbability)
        {
            int feasCount = _feasibleCount;
            int[] feasCells = _feasibleCells;
            int idxA = r.NextInt(feasCount);
            cellA = feasCells[idxA];
            if (filled >= 2 && r.NextFloat() < crossoverRate)
            {
                if (feasCount >= 2)
                {
                    int idxB = r.NextInt(feasCount - 1);
                    if (idxB >= idxA) idxB++;
                    cellB = feasCells[idxB];
                }
                else
                {
                    int idxB = r.NextInt(filled - 1);
                    int cand = cells[idxB];
                    cellB = cand == cellA ? cells[idxB + 1] : cand;
                }
            }
            else
            {
                cellB = -1;
            }
            rng = r;
            return;
        }

        if (_selection == MapElitesSelection.Curiosity)
        {
            int idxA = SampleCuriosityIndex(ref r);
            cellA = cells[idxA];
            if (filled >= 2 && r.NextFloat() < crossoverRate)
            {
                int idxB = SampleCuriosityIndex(ref r);
                if (idxB == idxA)
                {
                    idxB = r.NextInt(filled - 1);
                    if (idxB >= idxA) idxB++;
                }
                cellB = cells[idxB];
            }
            else
            {
                cellB = -1;
            }
            rng = r;
            return;
        }

        int uIdxA = r.NextInt(filled);
        cellA = cells[uIdxA];
        if (filled >= 2 && r.NextFloat() < crossoverRate)
        {
            int uIdxB = r.NextInt(filled - 1);
            if (uIdxB >= uIdxA) uIdxB++;
            cellB = cells[uIdxB];
        }
        else
        {
            cellB = -1;
        }
        rng = r;
    }

    private void FallbackRange(int start, int end)
    {
        if (start >= end) return;
        int nextGeneration = Generation + 1;
        ulong randStream = RngStreams.FallbackRandom(Generation);
        try { _problem.Randomize(_batch, start, end, _seed, randStream); }
        catch (Exception ex) when (ex is not EvaluationException and not OperationCanceledException)
        { EvaluationErrors.ThrowRandomize(_problem, _batch, start, end, _seed, randStream, EngineNames.MapElites, nextGeneration, ex); }

        ulong repairStream = RngStreams.Repair(nextGeneration);
        try { _problem.Repair(_batch, start, end, _seed, repairStream); }
        catch (Exception ex) when (ex is not EvaluationException and not OperationCanceledException)
        { EvaluationErrors.ThrowRepair(_problem, _batch, start, end, _seed, repairStream, EngineNames.MapElites, nextGeneration, ex); }

        try { _problem.Evaluate(_batch, _batchScores, _batchDescriptors, _batchViolations, start, end); }
        catch (Exception ex) when (ex is not EvaluationException and not OperationCanceledException)
        { EvaluationErrors.ThrowEvaluate(_problem, _batch, _batchScores, _batchDescriptors, _batchViolations, start, end, EngineNames.MapElites, nextGeneration, _seed, ex); }
    }

    private int TryInsert(PopulationStorage source, int sourceIndex, double score, ReadOnlySpan<double> descriptors, double violation, int targetGeneration)
    {
        int cell = LocateCell(descriptors);
        if (cell < 0) return -1;

        if (!_occupied[cell])
        {
            _occupied[cell] = true;
            _filledCells[_filledCount++] = cell;
        }
        else
        {
            double cv = _constrained ? _violations[cell] : 0.0;
            if (!SelectionMath.IsBetterPair(score, violation, _scores[cell], cv)) return -1;
        }

        source.CopyToUnchecked<TGenome>(sourceIndex, _archive, cell);
        _scores[cell] = score;
        if (_constrained) _violations[cell] = violation;
        if (violation == 0.0 && !_feasible[cell])
        {
            _feasible[cell] = true;
            _feasibleCells[_feasibleCount++] = cell;
        }
        if (_selection == MapElitesSelection.Curiosity) _curiosity[cell] = 0.0f;
        descriptors.CopyTo(_archiveDescriptors.AsSpan(cell * _descriptorCount, _descriptorCount));

        if (!_hasBest || SelectionMath.IsBetterPair(score, violation, _bestScore, _bestViolation))
        {
            _archive.CopyToUnchecked<TGenome>(cell, _bestStore, 0);
            _bestCellIndex = cell;
            _bestScore = score;
            _bestViolation = violation;
            _hasBest = true;
            _bestGeneration = targetGeneration;
        }

        return cell;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void CheckCellIndex(int cellIndex)
    {
        if ((uint)cellIndex >= (uint)CellCount)
            throw new ArgumentOutOfRangeException(nameof(cellIndex), cellIndex, $"Must be in [0, {CellCount}).");
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void CheckOccupied(int cellIndex)
    {
        CheckCellIndex(cellIndex);
        if (!_occupied[cellIndex])
            throw new InvalidOperationException($"Archive cell {cellIndex} is empty.");
    }
}
