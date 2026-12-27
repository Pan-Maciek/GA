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
public sealed class MapElites<TGenome>
    where TGenome : IGenome<TGenome>, allows ref struct
{
    private const ulong RandomizeStream = ulong.MaxValue;
    private const ulong InitializeStream = 1UL << 63;

    private static ulong RepairStream(int generation) => ulong.MaxValue - 1 - (ulong)generation;
    private static ulong FallbackRandomStream(int generation) => (1UL << 62) + (ulong)generation;
    private static ulong InjectStream(int generation, int count) => (1UL << 61) + ((ulong)generation << 20) + (ulong)count;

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
    private readonly double[] _scores;
    private readonly double[] _violations;
    private readonly double[] _archiveDescriptors;
    private readonly int[] _filledCells;
    private int _filledCount;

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

        if (!(Options.CrossoverRate >= 0f && Options.CrossoverRate <= 1f))
            throw new ArgumentOutOfRangeException(nameof(MapElitesOptions.CrossoverRate), Options.CrossoverRate, "Must be in [0, 1].");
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
            var axis = new DescriptorAxis(src.Name, src.Min, src.Max, bins);
            _descriptors[i] = axis;
            _mins[i] = axis.Min;
            _maxs[i] = axis.Max;
            _invWidths[i] = 1.0 / (axis.Max - axis.Min);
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
        _rate = Options.MutationRate
            ?? gaDefaults.MutationRate
            ?? (_shape?.RecommendedOptions ?? TGenome.RecommendedOptions).MutationRate
            ?? Rate.Fixed(1f / Math.Max(1, _geneCount));
        _mutationRate = float.NaN;
        UpdateMutationRate();

        _archive = PopulationStorage.For<TGenome>(CellCount, _shape);
        _occupied = new bool[CellCount];
        _scores = new double[CellCount];
        _violations = _constrained ? new double[CellCount] : [];
        _archiveDescriptors = new double[CellCount * d];
        _filledCells = new int[CellCount];

        _batch = PopulationStorage.For<TGenome>(batchSize, _shape);
        _batchScores = new double[batchSize];
        _batchDescriptors = new double[batchSize * d];
        _batchViolations = _constrained ? new double[batchSize] : [];

        _injectStore = PopulationStorage.For<TGenome>(1, _shape);
        _injectDescriptor = new double[d];
        _injectViolation = _constrained ? new double[1] : [];

        _bestStore = PopulationStorage.For<TGenome>(1, _shape);

        int effectiveDegree = Options.Parallel
            ? Math.Min(Options.MaxDegreeOfParallelism ?? Environment.ProcessorCount, Environment.ProcessorCount)
            : 1;
        if (effectiveDegree > 1)
            _runner = new ParallelChunkRunner(effectiveDegree - 1);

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
    public double Coverage => (double)_filledCount / CellCount;
    public int BatchSize { get; }
    public int Generation { get; private set; }
    public long Evaluations { get; private set; }
    public TimeSpan Elapsed => TimeSpan.FromTicks(_elapsedTicks);
    public float MutationRate => _mutationRate;

    /// <summary>Generations since the archive last gained a new cell or improved any elite.</summary>
    public int StagnantGenerations => Generation - _lastArchiveChangeGeneration;

    /// <summary>Flat indices of all currently occupied archive cells.</summary>
    public ReadOnlySpan<int> FilledCellIndices => _filledCells.AsSpan(0, _filledCount);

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
                bin = (int)((v - min) * _invWidths[d] * bins);
                if (bin >= bins) bin = bins - 1;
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
        var record = new byte[_archive.RecordSize];
        _archive.RecordBytes(cellIndex).CopyTo(record);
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
        TGenome.Copy(genome, _injectStore.ViewUnchecked<TGenome>(0));
        _problem.Repair(_injectStore, 0, 1, _seed, InjectStream(Generation, _injectCount++));
        _problem.Evaluate(_injectStore, _injectScore, _injectDescriptor, _injectViolation, 0, 1);
        Evaluations++;
        bool accepted = TryInsert(_injectStore, 0, _injectScore[0], _injectDescriptor, _constrained ? _injectViolation[0] : 0.0, Generation);
        if (accepted) _lastArchiveChangeGeneration = Generation;
        return accepted;
    }

    /// <summary>Advances the archive by one batch of <see cref="BatchSize"/> offspring.</summary>
    public void Step()
    {
        long start = Stopwatch.GetTimestamp();
        UpdateMutationRate();

        ForRange(0, BatchSize, _filledCount > 0 ? _breedRange : _fallbackRange, ref _ticksPerIndividual);

        bool archiveChanged = false;
        int d = _descriptorCount;
        int nextGeneration = Generation + 1;
        for (int i = 0; i < BatchSize; i++)
        {
            double v = _constrained ? _batchViolations[i] : 0.0;
            if (TryInsert(_batch, i, _batchScores[i], _batchDescriptors.AsSpan(i * d, d), v, nextGeneration))
                archiveChanged = true;
        }

        Generation++;
        Evaluations += BatchSize;
        if (archiveChanged) _lastArchiveChangeGeneration = Generation;
        _elapsedTicks += Stopwatch.GetElapsedTime(start).Ticks;

        if (_hasBest && _bestGeneration == Generation) BestImproved?.Invoke(this);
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

    private StopReason RunCore(int generations, Func<MapElites<TGenome>, bool>? stop, CancellationToken cancellationToken)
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

    private void UpdateMutationRate()
    {
        float rate = _rate.Get(new RateContext(Generation, _defaultMaxGenerations, StagnantGenerations, _geneCount));
        if (!(rate >= 0f && rate <= 1f))
            throw new ArgumentOutOfRangeException(nameof(MapElitesOptions.MutationRate), rate, "Must be a probability in [0, 1].");
        if (rate == _mutationRate) return;
        _mutationRate = rate;
        _mutationSkip = new GeometricSkip(rate);
    }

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
            _problem.Randomize(storage, start, end, _seed, RandomizeStream);
            _problem.Initialize(storage, start, end, _seed, InitializeStream);
            _problem.Repair(storage, start, end, _seed, RepairStream(0));
            _problem.Evaluate(storage, scores, descriptors, violations, start, end);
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

    private void BreedRange(int start, int end)
    {
        if (start >= end) return;
        int filled = _filledCount;
        int[] cells = _filledCells;
        float crossoverRate = Options.CrossoverRate;
        PopulationStorage archive = _archive, batch = _batch;
        GeometricSkip mutationSkip = _mutationSkip;
        ulong streamKey = Rng.StreamKey(_seed, (ulong)Generation);

        for (int i = start; i < end; i++)
        {
            var rng = Rng.FromStreamKey(streamKey, (ulong)i);
            int idxA = rng.NextInt(filled);
            int cellA = cells[idxA];
            TGenome child = batch.ViewUnchecked<TGenome>(i);

            if (filled >= 2 && rng.NextFloat() < crossoverRate)
            {
                int idxB = rng.NextInt(filled - 1);
                if (idxB >= idxA) idxB++;
                int cellB = cells[idxB];
                TGenome.Crossover(archive.ViewUnchecked<TGenome>(cellA), archive.ViewUnchecked<TGenome>(cellB), child, ref rng);
            }
            else
            {
                archive.CopyToUnchecked<TGenome>(cellA, batch, i);
            }

            TGenome.Mutate(child, mutationSkip, ref rng);
        }

        _problem.Repair(batch, start, end, _seed, RepairStream(Generation + 1));
        _problem.Evaluate(batch, _batchScores, _batchDescriptors, _batchViolations, start, end);
    }

    private void FallbackRange(int start, int end)
    {
        if (start >= end) return;
        _problem.Randomize(_batch, start, end, _seed, FallbackRandomStream(Generation));
        _problem.Repair(_batch, start, end, _seed, RepairStream(Generation + 1));
        _problem.Evaluate(_batch, _batchScores, _batchDescriptors, _batchViolations, start, end);
    }

    private bool TryInsert(PopulationStorage source, int sourceIndex, double score, ReadOnlySpan<double> descriptors, double violation, int targetGeneration)
    {
        int cell = LocateCell(descriptors);
        if (cell < 0) return false;

        if (!_occupied[cell])
        {
            _occupied[cell] = true;
            _filledCells[_filledCount++] = cell;
        }
        else
        {
            double cv = _constrained ? _violations[cell] : 0.0;
            bool better = violation != cv ? violation < cv : score > _scores[cell];
            if (!better) return false;
        }

        source.CopyToUnchecked<TGenome>(sourceIndex, _archive, cell);
        _scores[cell] = score;
        if (_constrained) _violations[cell] = violation;
        descriptors.CopyTo(_archiveDescriptors.AsSpan(cell * _descriptorCount, _descriptorCount));

        if (!_hasBest || (violation != _bestViolation ? violation < _bestViolation : score > _bestScore))
        {
            _archive.CopyToUnchecked<TGenome>(cell, _bestStore, 0);
            _bestCellIndex = cell;
            _bestScore = score;
            _bestViolation = violation;
            _hasBest = true;
            _bestGeneration = targetGeneration;
        }

        return true;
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
