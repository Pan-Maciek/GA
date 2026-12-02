using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;

namespace GA;

public sealed record GaOptions
{
    public int PopulationSize { get; init; } = 200;

    /// <summary>Per-scalar (or per-bit) mutation probability in [0, 1]. Defaults to 1 / gene count.</summary>
    public float? MutationRate { get; init; }

    /// <summary>Probability in [0, 1] that a child is produced by crossover instead of copying a parent.</summary>
    public float CrossoverRate { get; init; } = 0.9f;

    /// <summary>Number of best individuals copied unchanged into the next generation. Must be less than <see cref="PopulationSize"/>.</summary>
    public int EliteCount { get; init; } = 2;

    public int TournamentSize { get; init; } = 3;

    /// <summary>Seed for reproducible runs. Random when null.</summary>
    public ulong? Seed { get; init; }

    public bool Parallel { get; init; } = true;

    /// <summary>
    /// Maximum number of threads used when <see cref="Parallel"/> is true (for example, physical core count
    /// when SIMD workloads saturate SMT siblings). Defaults to <see cref="Environment.ProcessorCount"/>.
    /// </summary>
    public int? MaxDegreeOfParallelism { get; init; }

    /// <summary>Generation budget used by <see cref="GeneticAlgorithm{TGenome}.Run()"/> and the stop-condition overload.</summary>
    public int MaxGenerations { get; init; } = 1000;
}

public static class GeneticAlgorithm
{
    /// <summary>
    /// Creates an engine for a genome that declares its own [Fitness] method. Without
    /// <paramref name="options"/> the genome's [Options] method or recommended options are used.
    /// </summary>
    public static GeneticAlgorithm<TGenome> Create<TGenome>(GaOptions? options = null)
        where TGenome : ISelfEvaluatingGenome<TGenome>, allows ref struct
        => new(TGenome.DefaultProblem, options);

    /// <summary>Like <see cref="Create{TGenome}(GaOptions?)"/>, adjusting the default options, e.g. <c>o =&gt; o with { Seed = 1 }</c>.</summary>
    public static GeneticAlgorithm<TGenome> Create<TGenome>(Func<GaOptions, GaOptions> configure)
        where TGenome : ISelfEvaluatingGenome<TGenome>, allows ref struct
        => new(TGenome.DefaultProblem, configure);
}

/// <summary>
/// Generational GA with tournament selection and elitism. Parents and children live in two
/// flat <see cref="PopulationStorage"/> buffers that are swapped every generation.
/// </summary>
/// <remarks>
/// The engine is generic only over the genome (a value type, so the JIT specialises everything
/// that touches genes). The problem is called through <see cref="IProblem{TGenome}"/> once per chunk.
/// </remarks>
public class GeneticAlgorithm<TGenome>
    where TGenome : IGenome<TGenome>, allows ref struct
{
    private const int MinChunkSize = 16;
    private const int MaxChunkSize = 512;
    private const int TargetChunksPerThread = 4;

    private readonly IProblem<TGenome> _problem;
    private readonly bool _minimize;
    private readonly bool _constrained;
    private readonly ulong _seed;
    private readonly float _mutationRate;
    private readonly int _tournamentSize;
    private readonly GeometricSkip _mutationSkip;
    private readonly int[] _elite;
    private readonly Action<int, int> _initRange;
    private readonly Action<int, int> _breedRange;
    private readonly ParallelChunkRunner? _runner;

    private PopulationStorage _current;
    private PopulationStorage _next;
    private double[] _scores;
    private double[] _nextScores;
    private double[] _violations;      // total constraint violation, 0 = feasible (all zero when unconstrained)
    private double[] _nextViolations;
    private int _bestIndex;

    /// <summary>Adjusts the problem's default options, e.g. <c>o =&gt; o with { Seed = 1 }</c>.</summary>
    public GeneticAlgorithm(IProblem<TGenome> problem, Func<GaOptions, GaOptions> configure)
        : this(problem, Configure(problem, configure))
    {
    }

    private static GaOptions Configure(IProblem<TGenome> problem, Func<GaOptions, GaOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(problem);
        ArgumentNullException.ThrowIfNull(configure);
        return configure(problem.CreateOptions())
            ?? throw new ArgumentException("The configure delegate returned null.", nameof(configure));
    }

    /// <param name="problem">Scores the genomes.</param>
    /// <param name="options">GA parameters; when null, <see cref="IProblem{TGenome}.CreateOptions"/> supplies them.</param>
    public GeneticAlgorithm(IProblem<TGenome> problem, GaOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(problem);
        Options = options ?? problem.CreateOptions();
        ArgumentOutOfRangeException.ThrowIfNegative(Options.MaxGenerations, nameof(GaOptions.MaxGenerations));
        ArgumentOutOfRangeException.ThrowIfLessThan(Options.PopulationSize, 1, nameof(GaOptions.PopulationSize));
        ArgumentOutOfRangeException.ThrowIfLessThan(Options.TournamentSize, 1, nameof(GaOptions.TournamentSize));
        ArgumentOutOfRangeException.ThrowIfNegative(Options.EliteCount, nameof(GaOptions.EliteCount));
        // At least one slot must be bred, otherwise the population can never change.
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(Options.EliteCount, Options.PopulationSize, nameof(GaOptions.EliteCount));
        if (Options.MutationRate is float mutationRate) ThrowIfNotProbability(mutationRate, nameof(GaOptions.MutationRate));
        ThrowIfNotProbability(Options.CrossoverRate, nameof(GaOptions.CrossoverRate));
        if (Options.MaxDegreeOfParallelism is int maxDegree)
            ArgumentOutOfRangeException.ThrowIfLessThan(maxDegree, 1, nameof(GaOptions.MaxDegreeOfParallelism));

        _problem = problem;
        _minimize = problem.Goal == Goal.Minimize;
        _constrained = problem.HasConstraints;
        _seed = Options.Seed ?? (ulong)Random.Shared.NextInt64();
        _mutationRate = Options.MutationRate ?? 1f / Math.Max(1, TGenome.GeneCount);
        _mutationSkip = new GeometricSkip(_mutationRate);
        _elite = new int[Options.EliteCount];
        _tournamentSize = Options.TournamentSize;

        int n = Options.PopulationSize;
        _current = PopulationStorage.For<TGenome>(n);
        _next = PopulationStorage.For<TGenome>(n);
        _scores = new double[n];
        _nextScores = new double[n];
        _violations = new double[n];
        _nextViolations = new double[n];
        _initRange = InitRange;
        _breedRange = BreedRange;
        int effectiveDegree = Options.Parallel
            ? Math.Min(Options.MaxDegreeOfParallelism ?? Environment.ProcessorCount, Environment.ProcessorCount)
            : 1;
        if (effectiveDegree > 1)
            _runner = new ParallelChunkRunner(effectiveDegree - 1);

        ForRange(0, n, _initRange);
        UpdateBest();
    }

    public GaOptions Options { get; }
    public IProblem<TGenome> Problem => _problem;
    public int PopulationSize => _scores.Length;
    public int Generation { get; private set; }

    public int BestIndex => _bestIndex;

    /// <summary>Fitness of the best individual, as returned by the [Fitness] method.</summary>
    /// <remarks>
    /// With constraints, "best" follows the feasibility rules: this is the fittest feasible individual when there
    /// is one, otherwise the least violating one. Check <see cref="BestIsFeasible"/> before trusting it.
    /// </remarks>
    public double BestFitness => GetFitness(_bestIndex);

    /// <summary>Total constraint violation of the best individual; 0 when it is feasible (or there are no constraints).</summary>
    public double BestViolation => _violations[_bestIndex];

    /// <summary>Whether the best individual satisfies every constraint.</summary>
    public bool BestIsFeasible => _violations[_bestIndex] == 0;

    /// <summary>
    /// View of the current best individual. It points into the population buffers, so it is
    /// only valid until the next <see cref="Step"/>.
    /// </summary>
    public TGenome Best => this[_bestIndex];

    /// <summary>View of individual <paramref name="index"/>; valid until the next <see cref="Step"/>.</summary>
    public TGenome this[int index] => _current.View<TGenome>(index);

    /// <summary>Fitness of individual <paramref name="index"/>, as returned by the [Fitness] method.</summary>
    public double GetFitness(int index) => _minimize ? -_scores[index] : _scores[index];

    /// <summary>Total constraint violation of individual <paramref name="index"/>; 0 when feasible.</summary>
    public double GetViolation(int index) => _violations[index];

    /// <summary>Canonical scores (higher is better) of the current population.</summary>
    public ReadOnlySpan<double> Scores => _scores;

    /// <summary>Total constraint violations (0 = feasible) of the current population.</summary>
    public ReadOnlySpan<double> Violations => _violations;

    /// <summary>Runs <see cref="GaOptions.MaxGenerations"/> generations.</summary>
    public void Run() => Run(Options.MaxGenerations);

    /// <summary>Runs until <paramref name="stop"/> returns true or <see cref="GaOptions.MaxGenerations"/> is reached.</summary>
    public void Run(Func<GeneticAlgorithm<TGenome>, bool> stop) => Run(Options.MaxGenerations, stop);

    public void Run(int generations)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(generations);
        for (int i = 0; i < generations; i++) Step();
    }

    /// <summary>Runs until <paramref name="stop"/> returns true or <paramref name="maxGenerations"/> is reached.</summary>
    public void Run(int maxGenerations, Func<GeneticAlgorithm<TGenome>, bool> stop)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxGenerations);
        ArgumentNullException.ThrowIfNull(stop);
        for (int i = 0; i < maxGenerations && !stop(this); i++) Step();
    }

    public void Step()
    {
        int elite = _elite.Length;
        SelectElite();
        for (int k = 0; k < elite; k++)
        {
            _current.CopyTo(_elite[k], _next, k);
            _nextScores[k] = _scores[_elite[k]];
            _nextViolations[k] = _violations[_elite[k]];
        }

        ForRange(elite, PopulationSize, _breedRange);

        (_current, _next) = (_next, _current);
        (_scores, _nextScores) = (_nextScores, _scores);
        (_violations, _nextViolations) = (_nextViolations, _violations);
        Generation++;
        UpdateBest();
    }

    private static void ThrowIfNotProbability(float value, string paramName)
    {
        if (!(value >= 0f && value <= 1f)) // also rejects NaN
            throw new ArgumentOutOfRangeException(paramName, value, "Must be a probability in [0, 1].");
    }

    private void InitRange(int start, int end)
    {
        for (int i = start; i < end; i++)
        {
            var rng = new Rng(_seed, ulong.MaxValue, (ulong)i);
            TGenome.Randomize(_current.View<TGenome>(i), ref rng);
        }
        _problem.Repair(_current, start, end, _seed, RepairStream(0));
        _problem.Evaluate(_current, _scores, start, end);
        if (_constrained) _problem.EvaluateConstraints(_current, _violations, start, end);
    }

    private void BreedRange(int start, int end)
    {
        float crossoverRate = Options.CrossoverRate;
        for (int i = start; i < end; i++)
        {
            var rng = new Rng(_seed, (ulong)Generation, (ulong)i);
            int pa = Tournament(ref rng);
            TGenome child = _next.View<TGenome>(i);

            if (rng.NextFloat() < crossoverRate)
            {
                int pb = Tournament(ref rng);
                TGenome.Crossover(_current.View<TGenome>(pa), _current.View<TGenome>(pb), child, ref rng);
            }
            else
            {
                _current.CopyTo(pa, _next, i);
            }

            TGenome.Mutate(child, _mutationSkip, ref rng);
        }
        // Repair and evaluate the chunk while it is still hot in cache.
        _problem.Repair(_next, start, end, _seed, RepairStream(Generation + 1));
        _problem.Evaluate(_next, _nextScores, start, end);
        if (_constrained) _problem.EvaluateConstraints(_next, _nextViolations, start, end);
    }

    /// <summary>Rng stream for repairing generation <paramref name="generation"/>; disjoint from the breeding streams (0, 1, ...) and initialisation (ulong.MaxValue).</summary>
    private static ulong RepairStream(int generation) => ulong.MaxValue - 1 - (ulong)generation;

    /// <summary>
    /// Deb's feasibility rules: lower total violation wins; equal violation (e.g. both feasible) falls back to the score.
    /// Without constraints every violation is 0, so this is a plain score comparison.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool Better(double[] scores, double[] violations, int a, int b)
    {
        double va = violations[a], vb = violations[b];
        return va != vb ? va < vb : scores[a] > scores[b];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int Tournament(ref Rng rng)
    {
        var scores = _scores;
        int best = rng.NextInt(scores.Length);
        int size = _tournamentSize;
        if (!_constrained)
        {
            // Every violation is 0: skip that array, random reads into it would double the cache footprint.
            for (int k = 1; k < size; k++)
            {
                int c = rng.NextInt(scores.Length);
                if (scores[c] > scores[best]) best = c;
            }
            return best;
        }
        var violations = _violations;
        for (int k = 1; k < size; k++)
        {
            int c = rng.NextInt(scores.Length);
            if (Better(scores, violations, c, best)) best = c;
        }
        return best;
    }

    /// <summary>Fills <see cref="_elite"/> with the indices of the top individuals (best first).</summary>
    private void SelectElite()
    {
        int k = _elite.Length;
        if (k == 0) return;
        int filled = 0;
        for (int i = 0; i < _scores.Length; i++)
        {
            if (filled == k && !Better(_scores, _violations, i, _elite[k - 1])) continue;
            int pos = filled < k ? filled++ : k - 1;
            while (pos > 0 && Better(_scores, _violations, i, _elite[pos - 1]))
            {
                _elite[pos] = _elite[pos - 1];
                pos--;
            }
            _elite[pos] = i;
        }
    }

    private void UpdateBest()
    {
        int best = 0;
        for (int i = 1; i < _scores.Length; i++)
            if (Better(_scores, _violations, i, best)) best = i;
        _bestIndex = best;
    }

    private void ForRange(int start, int end, Action<int, int> body)
    {
        int count = end - start;
        if (count <= 0) return;
        if (_runner is null || count <= MinChunkSize)
        {
            body(start, end);
            return;
        }
        int chunkSize = Math.Clamp(count / (_runner.Degree * TargetChunksPerThread), MinChunkSize, MaxChunkSize);
        _runner.Run(start, end, chunkSize, body);
    }
}

/// <summary>
/// Reusable zero-allocation work-stealing chunk runner over <see cref="ThreadPool.UnsafeQueueUserWorkItem(IThreadPoolWorkItem, bool)"/>.
/// Avoids <see cref="Parallel.For(int, int, Action{int})"/>'s per-generation closure/replicator allocations and per-chunk clock polling.
/// </summary>
internal sealed class ParallelChunkRunner
{
    private readonly Worker[] _workers;
    private readonly SemaphoreSlim _done = new(0, 1);
    private Action<int, int>? _body;
    private int _start;
    private int _end;
    private int _chunkSize;
    private int _chunks;
    private int _nextChunk;
    private int _remainingParticipants;
    private Exception? _exception;

    public ParallelChunkRunner(int maxWorkers)
    {
        if (maxWorkers <= 0)
        {
            _workers = [];
            return;
        }
        _workers = new Worker[maxWorkers];
        for (int i = 0; i < maxWorkers; i++)
            _workers[i] = new Worker(this);
    }

    public int Degree => _workers.Length + 1;

    public void Run(int start, int end, int chunkSize, Action<int, int> body)
    {
        int chunks = (end - start + chunkSize - 1) / chunkSize;
        int workerCount = Math.Min(chunks - 1, _workers.Length);
        if (workerCount <= 0)
        {
            body(start, end);
            return;
        }

        _body = body;
        _start = start;
        _end = end;
        _chunkSize = chunkSize;
        _chunks = chunks;
        _nextChunk = 0;
        _exception = null;
        Volatile.Write(ref _remainingParticipants, workerCount + 1);

        for (int i = 0; i < workerCount; i++)
            ThreadPool.UnsafeQueueUserWorkItem(_workers[i], preferLocal: false);

        DrainChunks(isCaller: true);

        if (_exception is Exception ex)
        {
            _exception = null;
            _body = null;
            ExceptionDispatchInfo.Capture(ex).Throw();
        }
    }

    private void DrainChunks(bool isCaller)
    {
        var body = _body!;
        int start = _start, end = _end, chunkSize = _chunkSize, chunks = _chunks;
        try
        {
            while (true)
            {
                int c = Interlocked.Increment(ref _nextChunk) - 1;
                if ((uint)c >= (uint)chunks) break;
                int s = start + c * chunkSize;
                body(s, Math.Min(s + chunkSize, end));
            }
        }
        catch (Exception ex)
        {
            Volatile.Write(ref _nextChunk, chunks);
            Interlocked.CompareExchange(ref _exception, ex, null);
        }
        finally
        {
            int left = Interlocked.Decrement(ref _remainingParticipants);
            if (isCaller)
            {
                if (left != 0) _done.Wait();
            }
            else if (left == 0)
            {
                _done.Release();
            }
        }
    }

    private sealed class Worker(ParallelChunkRunner owner) : IThreadPoolWorkItem
    {
        public void Execute() => owner.DrainChunks(isCaller: false);
    }
}
