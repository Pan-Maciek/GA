using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;

namespace GA;

public sealed record GaOptions
{
    public int PopulationSize { get; init; } = 200;

    /// <summary>
    /// Per-scalar (or per-bit) mutation probability in [0, 1]. One of the rates in <see cref="Rate"/>
    /// (fixed or changing during the run) or a custom <see cref="IRate"/>. Defaults to the genome's recommended rate.
    /// </summary>
    public IRate? MutationRate { get; init; }

    /// <summary>Probability in [0, 1] that a child is produced by crossover instead of copying a parent.</summary>
    public float CrossoverRate { get; init; } = 0.9f;

    /// <summary>Number of best individuals copied unchanged into the next generation. Must be less than <see cref="PopulationSize"/>.</summary>
    public int EliteCount { get; init; } = 2;

    /// <summary>
    /// When true, a child whose genes are identical to one of its parents (after mutation and repair) takes over that
    /// parent's score and violation instead of being evaluated again. Default false. Worth it when a fitness call takes
    /// tens of microseconds or more; comparing the genes costs more than it saves when fitness is cheap. Leave it off when
    /// evaluating the same genes twice can give different results: a random fitness, or data that changes during the run.
    /// </summary>
    public bool SkipUnchangedChildren { get; init; }

    /// <summary>
    /// When true, a child with exactly the same genes as another individual of the new generation is mutated again (and
    /// repaired) before it is evaluated. Default false. Keeps diversity up and saves evaluations that would tell nothing new
    /// in genomes that converge to copies: permutations, small integer ranges, bits. Leave it off for real genes, which rarely have duplicates. Best effort:
    /// duplicates can remain when the mutation rate is tiny or 0, or when there are fewer distinct genomes than individuals.
    /// The initial population and the elite are never changed.
    /// </summary>
    public bool MutateDuplicates { get; init; }

    /// <summary>How parents are chosen: one of the methods in <see cref="GA.Selection"/> or a custom <see cref="ISelection"/>.</summary>
    public ISelection Selection { get; init; } = new TournamentSelection();

    /// <summary>Seed for reproducible runs. Random when null.</summary>
    public ulong? Seed { get; init; }

    public bool Parallel { get; init; } = true;

    /// <summary>
    /// Maximum number of threads used when <see cref="Parallel"/> is true (for example, physical core count
    /// when SIMD workloads saturate SMT siblings). Defaults to <see cref="Environment.ProcessorCount"/>.
    /// </summary>
    public int? MaxDegreeOfParallelism { get; init; }

    /// <summary>Generation budget used by <see cref="GeneticAlgorithm{TGenome}.Run(CancellationToken)"/> and the stop-condition overload.</summary>
    public int MaxGenerations { get; init; } = 1000;

    /// <summary>
    /// Time budget of the engine; null (the default) means no limit. Every <c>Run</c> overload stops once
    /// <see cref="GeneticAlgorithm{TGenome}.Elapsed"/> reaches it, checked before each generation, so a run can overshoot
    /// by up to one generation. Must be positive.
    /// </summary>
    public TimeSpan? MaxDuration { get; init; }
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

    /// <summary>
    /// Continues a run saved with <see cref="GeneticAlgorithm{TGenome}.SaveCheckpoint(string)"/>. The options are not part of
    /// a checkpoint: pass the same <paramref name="configure"/> as for the original run to get exactly the run that would
    /// have happened without the interruption. See <see cref="Resume{TGenome}(IProblem{TGenome}, Stream, Func{GaOptions, GaOptions})"/>.
    /// </summary>
    public static GeneticAlgorithm<TGenome> Resume<TGenome>(IProblem<TGenome> problem, string path, Func<GaOptions, GaOptions>? configure = null)
        where TGenome : IGenome<TGenome>, allows ref struct
    {
        using var file = File.OpenRead(path);
        return Resume(problem, file, configure);
    }

    /// <summary>Continues a run saved with <see cref="GeneticAlgorithm{TGenome}.SaveCheckpoint(Stream)"/>.</summary>
    /// <param name="problem">Must hold the same data as in the original run: the saved scores are not computed again.</param>
    /// <param name="checkpoint">Read from its current position up to the end of the checkpoint.</param>
    /// <param name="configure">
    /// Adjusts the problem's default options. <see cref="GaOptions.PopulationSize"/> must be the saved one; everything else may
    /// differ. Without a <see cref="GaOptions.Seed"/> the saved seed is used.
    /// </param>
    /// <exception cref="InvalidDataException">Not a checkpoint, damaged, or of a different genome, goal or population size.</exception>
    public static GeneticAlgorithm<TGenome> Resume<TGenome>(IProblem<TGenome> problem, Stream checkpoint, Func<GaOptions, GaOptions>? configure = null)
        where TGenome : IGenome<TGenome>, allows ref struct
    {
        ArgumentNullException.ThrowIfNull(problem);
        ArgumentNullException.ThrowIfNull(checkpoint);
        var options = configure is null ? null : GeneticAlgorithm<TGenome>.Configure(problem, configure);
        return new GeneticAlgorithm<TGenome>(problem, options, new CheckpointReader(checkpoint));
    }

    /// <summary>Continues the run of a genome that declares its own [Fitness] method.</summary>
    public static GeneticAlgorithm<TGenome> Resume<TGenome>(string path, Func<GaOptions, GaOptions>? configure = null)
        where TGenome : ISelfEvaluatingGenome<TGenome>, allows ref struct
        => Resume(TGenome.DefaultProblem, path, configure);

    /// <summary>Continues the run of a genome that declares its own [Fitness] method.</summary>
    public static GeneticAlgorithm<TGenome> Resume<TGenome>(Stream checkpoint, Func<GaOptions, GaOptions>? configure = null)
        where TGenome : ISelfEvaluatingGenome<TGenome>, allows ref struct
        => Resume(TGenome.DefaultProblem, checkpoint, configure);
}

/// <summary>
/// Generational GA with configurable parent selection (<see cref="ISelection"/>) and elitism. Parents and children live in two
/// flat <see cref="PopulationStorage"/> buffers that are swapped every generation.
/// </summary>
/// <remarks>
/// The engine is generic only over the genome (a value type, so the JIT specialises everything
/// that touches genes). The problem is called through <see cref="IProblem{TGenome}"/> once per chunk.
/// </remarks>
public partial class GeneticAlgorithm<TGenome>
    where TGenome : IGenome<TGenome>, allows ref struct
{
    private const int GroupedChunkSize = 16;      // cheap individuals are never handed out in smaller chunks
    private const int MaxChunkSize = 512;
    private const int TargetChunksPerThread = 4;
    private const double MinChunkMicroseconds = 50; // slower individuals may go below GroupedChunkSize
    private const double MaxChunkMicroseconds = 500; // limits how long threads wait for the last chunk

    private readonly IProblem<TGenome> _problem;
    private readonly bool _minimize;
    private readonly bool _constrained;
    private readonly ulong _seed;
    private readonly IRate _rate;
    private float _mutationRate;
    private readonly IParentSelector _selector;
    private GeometricSkip _mutationSkip;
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
    private readonly int[] _parentA, _parentB; // of each child being bred; empty unless unchanged children are skipped
    private int _bestIndex;
    private readonly PopulationStorage _bestStore;  // one record: the best individual ever seen
    private double _bestScore;                      // canonical score and violation of _bestStore's record
    private double _bestViolation;
    private bool _hasBest;
    private int _bestGeneration;                    // the generation _bestStore's record comes from
    private long _elapsedTicks;
    private double _ticksPerIndividual;             // thread time per individual in the last generation; only steers the chunk size

    // Only used with MutateDuplicates, which breeds and evaluates in separate passes.
    private const int DuplicateRounds = 3;          // how often the new generation is searched for duplicates
    private const int MutationsPerRound = 16;       // a mutation may change nothing, so it is repeated up to this often
    private readonly Action<int, int> _evaluateRange, _mutateDuplicatesRange;
    private readonly ulong[] _hashes;               // of each record in _next; empty when duplicates are allowed
    private readonly int[] _duplicateOf;            // an earlier individual with the same genes, or -1
    private readonly int[] _hashTable;              // open addressing: index + 1, 0 = free
    private int _duplicateRound;
    private double _breedTicks, _duplicateTicks;    // like _ticksPerIndividual, for the other two passes

    /// <summary>Adjusts the problem's default options, e.g. <c>o =&gt; o with { Seed = 1 }</c>.</summary>
    public GeneticAlgorithm(IProblem<TGenome> problem, Func<GaOptions, GaOptions> configure)
        : this(problem, Configure(problem, configure))
    {
    }

    internal static GaOptions Configure(IProblem<TGenome> problem, Func<GaOptions, GaOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(problem);
        ArgumentNullException.ThrowIfNull(configure);
        return configure(problem.CreateOptions())
            ?? throw new ArgumentException("The configure delegate returned null.", nameof(configure));
    }

    /// <param name="problem">Scores the genomes.</param>
    /// <param name="options">GA parameters; when null, <see cref="IProblem{TGenome}.CreateOptions"/> supplies them.</param>
    public GeneticAlgorithm(IProblem<TGenome> problem, GaOptions? options = null)
        : this(problem, options, checkpoint: null)
    {
    }

    /// <summary>Continues from <paramref name="checkpoint"/> when there is one, otherwise creates an initial population.</summary>
    internal GeneticAlgorithm(IProblem<TGenome> problem, GaOptions? options, CheckpointReader? checkpoint)
    {
        ArgumentNullException.ThrowIfNull(problem);
        Options = options ?? problem.CreateOptions();
        ArgumentOutOfRangeException.ThrowIfNegative(Options.MaxGenerations, nameof(GaOptions.MaxGenerations));
        ArgumentOutOfRangeException.ThrowIfLessThan(Options.PopulationSize, 1, nameof(GaOptions.PopulationSize));
        ArgumentOutOfRangeException.ThrowIfNegative(Options.EliteCount, nameof(GaOptions.EliteCount));
        // At least one slot must be bred, otherwise the population can never change.
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(Options.EliteCount, Options.PopulationSize, nameof(GaOptions.EliteCount));
        ArgumentNullException.ThrowIfNull(Options.Selection, nameof(GaOptions.Selection));
        if (Options.MaxDuration is TimeSpan maxDuration)
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(maxDuration, TimeSpan.Zero, nameof(GaOptions.MaxDuration));
        ThrowIfNotProbability(Options.CrossoverRate, nameof(GaOptions.CrossoverRate));
        if (Options.MaxDegreeOfParallelism is int maxDegree)
            ArgumentOutOfRangeException.ThrowIfLessThan(maxDegree, 1, nameof(GaOptions.MaxDegreeOfParallelism));

        _problem = problem;
        _minimize = problem.Goal == Goal.Minimize;
        _constrained = problem.HasConstraints;
        if (checkpoint is not null) CheckCompatible(checkpoint.Info);
        _seed = Options.Seed ?? checkpoint?.Info.Seed ?? (ulong)Random.Shared.NextInt64();
        _rate = Options.MutationRate ?? TGenome.RecommendedOptions.MutationRate ?? Rate.Fixed(1f / Math.Max(1, TGenome.GeneCount));
        _mutationRate = float.NaN; // differs from every valid rate
        UpdateMutationRate();
        _elite = new int[Options.EliteCount];

        int n = Options.PopulationSize;
        _current = PopulationStorage.For<TGenome>(n);
        _next = PopulationStorage.For<TGenome>(n);
        _scores = new double[n];
        _nextScores = new double[n];
        _violations = new double[n];
        _nextViolations = new double[n];
        _parentA = Options.SkipUnchangedChildren ? new int[n] : [];
        _parentB = Options.SkipUnchangedChildren ? new int[n] : [];
        _bestStore = PopulationStorage.For<TGenome>(1);
        _selector = Options.Selection.CreateSelector(n, _elite.Length)
            ?? throw new ArgumentException("CreateSelector returned null.", nameof(GaOptions.Selection));
        _initRange = InitRange;
        _breedRange = BreedRange;
        _evaluateRange = EvaluateChildren;
        _mutateDuplicatesRange = MutateDuplicatesRange;
        _hashes = Options.MutateDuplicates ? new ulong[n] : [];
        _duplicateOf = Options.MutateDuplicates ? new int[n] : [];
        _hashTable = Options.MutateDuplicates ? new int[BitOperations.RoundUpToPowerOf2((uint)n * 2)] : [];
        int effectiveDegree = Options.Parallel
            ? Math.Min(Options.MaxDegreeOfParallelism ?? Environment.ProcessorCount, Environment.ProcessorCount)
            : 1;
        if (effectiveDegree > 1)
            _runner = new ParallelChunkRunner(effectiveDegree - 1);

        if (checkpoint is not null)
        {
            Restore(checkpoint);
            return;
        }
        long start = Stopwatch.GetTimestamp();
        ForRange(0, n, _initRange, ref _ticksPerIndividual);
        UpdateBest();
        _elapsedTicks = Stopwatch.GetElapsedTime(start).Ticks;
    }

    public GaOptions Options { get; }
    public IProblem<TGenome> Problem => _problem;
    public int PopulationSize => _scores.Length;
    public int Generation { get; private set; }

    /// <summary>
    /// Time spent so far on the initial population (in the constructor) and inside <see cref="Step"/>, which includes
    /// the generations of every <c>Run</c>, <see cref="Inject"/> and <see cref="Replace"/>. It does not count time between calls. Compared with
    /// <see cref="GaOptions.MaxDuration"/> by the <c>Run</c> overloads.
    /// </summary>
    public TimeSpan Elapsed => TimeSpan.FromTicks(_elapsedTicks);

    /// <summary>
    /// Generations since <see cref="Best"/> last improved; 0 right after an improvement. Any strict improvement counts,
    /// however small. For stop conditions, e.g. <c>ga.Run(stop: g =&gt; g.StagnantGenerations &gt;= 200)</c>.
    /// </summary>
    public int StagnantGenerations => Generation - _bestGeneration;

    /// <summary>
    /// Index in the current population of this generation's best individual (see <see cref="Scores"/>, <see cref="this[int]"/>).
    /// This is not the best ever seen: that is <see cref="Best"/>, and it can be better than every current individual
    /// when <see cref="GaOptions.EliteCount"/> is 0.
    /// </summary>
    public int BestIndex => _bestIndex;

    /// <summary>The mutation rate the current generation was bred with (before the first <see cref="Step"/>: the one it will use).</summary>
    public float MutationRate => _mutationRate;

    /// <summary>Fitness of the best individual ever seen (including the initial population), as returned by the [Fitness] method.</summary>
    /// <remarks>
    /// With constraints, "best" follows the feasibility rules: this is the fittest feasible individual when there
    /// is one, otherwise the least violating one. Check <see cref="BestIsFeasible"/> before trusting it. It never
    /// regresses, even with <see cref="GaOptions.EliteCount"/> 0.
    /// </remarks>
    public double BestFitness => _minimize ? -_bestScore : _bestScore;

    /// <summary>Total constraint violation of <see cref="Best"/>; 0 when it is feasible (or there are no constraints).</summary>
    public double BestViolation => _bestViolation;

    /// <summary>Whether <see cref="Best"/> satisfies every constraint.</summary>
    public bool BestIsFeasible => _bestViolation == 0;

    /// <summary>
    /// The best individual ever seen, kept in a buffer of its own. The view stays valid for as long as the engine lives
    /// and is not affected by later <see cref="Step"/>s or by changes to the population, but it is live: it shows the
    /// new best after an improvement. Use <see cref="SnapshotBest"/> for a copy that never changes.
    /// </summary>
    public TGenome Best => _bestStore.View<TGenome>(0);

    /// <summary>
    /// Raised at the end of every <see cref="Step"/> (so for each generation of a <c>Run</c>), on the thread that called it,
    /// after <see cref="BestImproved"/>. The population is complete and nothing else touches it, so the handler may read
    /// everything, but the engine waits for it: copy what a visualization needs and draw it elsewhere.
    /// </summary>
    /// <remarks>
    /// Time spent in handlers does not count towards <see cref="Elapsed"/>. An exception leaves <see cref="Step"/>; the
    /// generation is finished by then, so the run can be continued. Handlers must not call <see cref="Step"/> or <c>Run</c>.
    /// To stop from a handler, cancel the token given to <c>Run</c>.
    /// </remarks>
    public event Action<GeneticAlgorithm<TGenome>>? GenerationCompleted;

    /// <summary>
    /// Raised like <see cref="GenerationCompleted"/>, but only after generations that improved <see cref="Best"/>. Not raised
    /// for the initial population: it is evaluated in the constructor, so read <see cref="Best"/> when subscribing.
    /// </summary>
    public event Action<GeneticAlgorithm<TGenome>>? BestImproved;

    /// <summary>Copies <see cref="Best"/> into a <see cref="Solution{TGenome}"/> that never changes afterwards. Allocates.</summary>
    public Solution<TGenome> SnapshotBest()
    {
        var storage = PopulationStorage.For<TGenome>(1);
        _bestStore.CopyTo(0, storage, 0);
        return new Solution<TGenome>(storage, BestFitness, _bestViolation);
    }

    /// <summary>
    /// View of individual <paramref name="index"/>; valid until the next <see cref="Step"/>. Genes written through a view
    /// between steps are not re-scored: <see cref="GetFitness"/>, <see cref="Scores"/> and the best-ever record keep the
    /// stored values, which go stale for that individual (and for its unchanged children, see
    /// <see cref="GaOptions.SkipUnchangedChildren"/>). Use <see cref="Replace"/> to put a whole genome there with its right fitness.
    /// </summary>
    public TGenome this[int index] => _current.View<TGenome>(index);

    /// <summary>Fitness of individual <paramref name="index"/>, as returned by the [Fitness] method.</summary>
    public double GetFitness(int index) => _minimize ? -_scores[index] : _scores[index];

    /// <summary>Total constraint violation of individual <paramref name="index"/>; 0 when feasible.</summary>
    public double GetViolation(int index) => _violations[index];

    /// <summary>Canonical scores (higher is better) of the current population.</summary>
    public ReadOnlySpan<double> Scores => _scores;

    /// <summary>Total constraint violations (0 = feasible) of the current population.</summary>
    public ReadOnlySpan<double> Violations => _violations;

    /// <summary>Runs <see cref="GaOptions.MaxGenerations"/> generations; see <see cref="Run(int, CancellationToken)"/>.</summary>
    public StopReason Run(CancellationToken cancellationToken = default) => Run(Options.MaxGenerations, cancellationToken);

    /// <summary>
    /// Runs until <paramref name="stop"/> returns true or <see cref="GaOptions.MaxGenerations"/> is reached; see
    /// <see cref="Run(int, Func{GeneticAlgorithm{TGenome}, bool}, CancellationToken)"/>.
    /// </summary>
    public StopReason Run(Func<GeneticAlgorithm<TGenome>, bool> stop, CancellationToken cancellationToken = default)
        => Run(Options.MaxGenerations, stop, cancellationToken);

    /// <summary>
    /// Runs up to <paramref name="generations"/> generations, stopping early once <see cref="Elapsed"/> reaches
    /// <see cref="GaOptions.MaxDuration"/> or <paramref name="cancellationToken"/> is cancelled. Both are checked before
    /// each generation and a generation is never interrupted, so a run can overshoot by one generation. The time budget
    /// belongs to the engine, not to a call: once it is used up, further <c>Run</c> calls return immediately.
    /// <see cref="Step"/> ignores it.
    /// </summary>
    /// <returns>Why the run ended. Cancellation does not throw: <see cref="Best"/> is valid and the run can be continued.</returns>
    public StopReason Run(int generations, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(generations);
        return RunCore(generations, null, cancellationToken);
    }

    /// <summary>
    /// Runs until <paramref name="stop"/> returns true, <paramref name="maxGenerations"/> is reached, the
    /// <see cref="GaOptions.MaxDuration"/> budget is used up or <paramref name="cancellationToken"/> is cancelled
    /// (see <see cref="Run(int, CancellationToken)"/>). <paramref name="stop"/> is called before each generation and
    /// once more after the last one.
    /// </summary>
    /// <returns>Why the run ended; when several reasons apply, the first in the order of <see cref="StopReason"/>.</returns>
    public StopReason Run(int maxGenerations, Func<GeneticAlgorithm<TGenome>, bool> stop, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxGenerations);
        ArgumentNullException.ThrowIfNull(stop);
        return RunCore(maxGenerations, stop, cancellationToken);
    }

    /// <summary>
    /// Replaces individual <paramref name="index"/> with a copy of <paramref name="genome"/>, which is repaired and evaluated like
    /// a new child, and updates <see cref="BestIndex"/> and, if it is better, <see cref="Best"/>. Allocates nothing.
    /// </summary>
    /// <remarks>
    /// Unlike writing through <see cref="this[int]"/>, this keeps the stored scores right. Call it between steps or in an event
    /// handler, never from two threads at once. The time counts towards <see cref="Elapsed"/>; <see cref="BestImproved"/> is not
    /// raised. When the evaluation throws, the population is unchanged.
    /// </remarks>
    /// <param name="index">In [0, <see cref="PopulationSize"/>).</param>
    /// <param name="genome">Any view, also one of this engine. Only read. Values are not clamped to the genes' domains.</param>
    public void Replace(int index, TGenome genome)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, PopulationSize);
        ReplaceAll([index], genome);
    }

    /// <summary>
    /// Replaces the <paramref name="count"/> worst individuals with copies of <paramref name="genome"/>, e.g. the best of another
    /// island or of an earlier run. The genome is repaired and evaluated once, however many copies there are. See
    /// <see cref="Replace"/> for the details.
    /// </summary>
    /// <param name="genome">Any view, also one of this engine. Only read. Values are not clamped to the genes' domains.</param>
    /// <param name="count">In [1, <see cref="PopulationSize"/>]. Nothing is allocated up to 64.</param>
    public void Inject(TGenome genome, int count = 1)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, PopulationSize);
        Span<int> worst = count <= 64 ? stackalloc int[count] : new int[count];
        SelectWorst(worst);
        ReplaceAll(worst, genome);
    }

    private void ReplaceAll(ReadOnlySpan<int> indices, TGenome genome)
    {
        long start = Stopwatch.GetTimestamp();
        // Between steps nothing in _next is needed, so the copy is prepared there: the genome may be a view of any individual.
        int scratch = indices[0];
        TGenome.Copy(genome, _next.View<TGenome>(scratch));
        _problem.Repair(_next, scratch, scratch + 1, _seed, InjectStream(Generation));
        EvaluateNext(scratch, scratch + 1);
        foreach (int index in indices)
        {
            _next.CopyTo(scratch, _current, index);
            _scores[index] = _nextScores[scratch];
            _violations[index] = _constrained ? _nextViolations[scratch] : 0;
        }
        UpdateBest();
        _elapsedTicks += Stopwatch.GetElapsedTime(start).Ticks;
    }

    /// <summary>Fills <paramref name="worst"/> with the indices of the worst individuals, worst first. Of equal ones the last are taken, so <see cref="BestIndex"/> comes last.</summary>
    private void SelectWorst(Span<int> worst)
    {
        int filled = 0;
        for (int i = _scores.Length - 1; i >= 0; i--)
        {
            if (filled == worst.Length && !SelectionMath.Better(_scores, _violations, worst[^1], i)) continue;
            int pos = filled < worst.Length ? filled++ : filled - 1;
            for (; pos > 0 && SelectionMath.Better(_scores, _violations, worst[pos - 1], i); pos--) worst[pos] = worst[pos - 1];
            worst[pos] = i;
        }
    }

    private StopReason RunCore(int generations, Func<GeneticAlgorithm<TGenome>, bool>? stop, CancellationToken cancellationToken)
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

    public void Step()
    {
        long start = Stopwatch.GetTimestamp();
        UpdateMutationRate();
        int elite = _elite.Length;
        SelectElite();
        for (int k = 0; k < elite; k++)
        {
            _current.CopyTo(_elite[k], _next, k);
            _nextScores[k] = _scores[_elite[k]];
            _nextViolations[k] = _violations[_elite[k]];
        }

        // Children use indices below PopulationSize of this stream, so the last index is free.
        var rng = new Rng(_seed, (ulong)Generation, ulong.MaxValue);
        _selector.Prepare(CreateSelectionContext(), ref rng);
        if (_hashes.Length == 0)
        {
            ForRange(elite, PopulationSize, _breedRange, ref _ticksPerIndividual);
        }
        else
        {
            ForRange(elite, PopulationSize, _breedRange, ref _breedTicks);
            MutateDuplicates();
            ForRange(elite, PopulationSize, _evaluateRange, ref _ticksPerIndividual);
        }

        (_current, _next) = (_next, _current);
        (_scores, _nextScores) = (_nextScores, _scores);
        (_violations, _nextViolations) = (_nextViolations, _violations);
        Generation++;
        UpdateBest();
        _elapsedTicks += Stopwatch.GetElapsedTime(start).Ticks;

        if (_bestGeneration == Generation) BestImproved?.Invoke(this);
        GenerationCompleted?.Invoke(this);
    }

    /// <summary>Asks for the rate of the generation about to be bred; the skip sampler is only rebuilt when it changes.</summary>
    private void UpdateMutationRate()
    {
        float rate = _rate.Get(new RateContext(Generation, Options.MaxGenerations, StagnantGenerations, TGenome.GeneCount));
        ThrowIfNotProbability(rate, nameof(GaOptions.MutationRate));
        if (rate == _mutationRate) return;
        _mutationRate = rate;
        _mutationSkip = new GeometricSkip(rate);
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
        _problem.Initialize(_current, start, end, _seed, InitializeStream);
        _problem.Repair(_current, start, end, _seed, RepairStream(0));
        _problem.Evaluate(_current, _scores, _violations, start, end);
    }

    private void BreedRange(int start, int end)
    {
        float crossoverRate = Options.CrossoverRate;
        var selector = _selector;
        var population = CreateSelectionContext();
        int elite = _elite.Length;
        bool skipUnchanged = _parentA.Length > 0;
        for (int i = start; i < end; i++)
        {
            var rng = new Rng(_seed, (ulong)Generation, (ulong)i);
            int pa = selector.Select(in population, i - elite, 0, ref rng);
            int pb = pa;
            TGenome child = _next.View<TGenome>(i);

            if (rng.NextFloat() < crossoverRate)
            {
                pb = selector.Select(in population, i - elite, 1, ref rng);
                TGenome.Crossover(_current.View<TGenome>(pa), _current.View<TGenome>(pb), child, ref rng);
            }
            else
            {
                _current.CopyTo(pa, _next, i);
            }

            TGenome.Mutate(child, _mutationSkip, ref rng);
            if (skipUnchanged) (_parentA[i], _parentB[i]) = (pa, pb);
        }
        // Repair and evaluate the chunk while it is still hot in cache.
        _problem.Repair(_next, start, end, _seed, RepairStream(Generation + 1));
        if (_hashes.Length == 0)
        {
            EvaluateChildren(start, end);
            return;
        }
        for (int i = start; i < end; i++) _hashes[i] = RecordHash.Compute(_next.RecordBytes(i));
    }

    /// <summary>Scores bred and repaired children, except unchanged ones when those are skipped.</summary>
    private void EvaluateChildren(int start, int end)
    {
        if (_parentA.Length == 0)
        {
            EvaluateNext(start, end);
            return;
        }
        // Evaluate the runs of changed children between the unchanged ones.
        int from = start;
        for (int i = start; i < end; i++)
        {
            int same = UnchangedFrom(i);
            if (same < 0) continue;
            _nextScores[i] = _scores[same];
            _nextViolations[i] = _violations[same];
            EvaluateNext(from, i);
            from = i + 1;
        }
        EvaluateNext(from, end);
    }

    /// <summary>Mutates children that equal an earlier individual of the new generation until they differ, in a few rounds.</summary>
    private void MutateDuplicates()
    {
        if (_mutationRate == 0) return;
        for (int i = 0; i < _elite.Length; i++) _hashes[i] = RecordHash.Compute(_next.RecordBytes(i));
        for (_duplicateRound = 0; _duplicateRound < DuplicateRounds && FindDuplicates(); _duplicateRound++)
            ForRange(_elite.Length, PopulationSize, _mutateDuplicatesRange, ref _duplicateTicks);
    }

    /// <summary>Fills <see cref="_duplicateOf"/>. Serial and in index order, so the result does not depend on threads.</summary>
    private bool FindDuplicates()
    {
        Array.Clear(_hashTable);
        int mask = _hashTable.Length - 1;
        bool found = false;
        for (int i = 0; i < _hashes.Length; i++)
        {
            int slot = (int)_hashes[i] & mask, same = -1;
            for (; _hashTable[slot] != 0; slot = (slot + 1) & mask)
            {
                int other = _hashTable[slot] - 1;
                if (_hashes[other] != _hashes[i] || !_next.RecordBytes(other).SequenceEqual(_next.RecordBytes(i))) continue;
                same = other;
                break;
            }
            _duplicateOf[i] = same;
            if (same < 0) _hashTable[slot] = i + 1;
            else found |= i >= _elite.Length;
        }
        return found;
    }

    private void MutateDuplicatesRange(int start, int end)
    {
        ulong stream = DuplicateStream(Generation, _duplicateRound);
        for (int i = start; i < end; i++)
        {
            int same = _duplicateOf[i]; // not a duplicate itself, so no thread writes it
            if (same < 0) continue;
            var rng = new Rng(_seed, stream, (ulong)i);
            for (int k = 0; k < MutationsPerRound && _next.RecordBytes(i).SequenceEqual(_next.RecordBytes(same)); k++)
                TGenome.Mutate(_next.View<TGenome>(i), _mutationSkip, ref rng);
            _problem.Repair(_next, i, i + 1, _seed, stream + 1);
            _hashes[i] = RecordHash.Compute(_next.RecordBytes(i));
        }
    }

    private void EvaluateNext(int start, int end)
    {
        if (start >= end) return;
        _problem.Evaluate(_next, _nextScores, _nextViolations, start, end);
    }

    /// <summary>The parent whose record is byte for byte the same as child <paramref name="i"/>'s, or -1.</summary>
    private int UnchangedFrom(int i)
    {
        var child = _next.RecordBytes(i);
        int a = _parentA[i], b = _parentB[i];
        if (child.SequenceEqual(_current.RecordBytes(a))) return a;
        return b != a && child.SequenceEqual(_current.RecordBytes(b)) ? b : -1;
    }

    /// <summary>Rng stream for repairing generation <paramref name="generation"/>; disjoint from the breeding streams (0, 1, ...) and initialisation (ulong.MaxValue).</summary>
    private static ulong RepairStream(int generation) => ulong.MaxValue - 1 - (ulong)generation;

    /// <summary>Rng stream for <c>[Initialize]</c>: 2^63 is above the breeding streams (generations, below 2^31) and below the repair streams (ulong.MaxValue - 1 - generation) and initialisation (ulong.MaxValue).</summary>
    private const ulong InitializeStream = 1UL << 63;

    /// <summary>Rng stream for mutating duplicates, and the one after it for repairing them: from 2^62 up, clear of all other streams.</summary>
    private static ulong DuplicateStream(int generation, int round) => (1UL << 62) + (ulong)generation * (2 * DuplicateRounds) + (ulong)round * 2;

    /// <summary>Rng stream for repairing injected genomes: from 2^61 up, clear of all other streams.</summary>
    private static ulong InjectStream(int generation) => (1UL << 61) + (ulong)generation;

    private SelectionContext CreateSelectionContext() => new(_scores, _violations, _elite, _constrained, Generation);

    /// <summary>Fills <see cref="_elite"/> with the indices of the top individuals (best first).</summary>
    private void SelectElite()
    {
        int k = _elite.Length;
        if (k == 0) return;
        int filled = 0;
        for (int i = 0; i < _scores.Length; i++)
        {
            if (filled == k && !SelectionMath.Better(_scores, _violations, i, _elite[k - 1])) continue;
            int pos = filled < k ? filled++ : k - 1;
            while (pos > 0 && SelectionMath.Better(_scores, _violations, i, _elite[pos - 1]))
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
            if (SelectionMath.Better(_scores, _violations, i, best)) best = i;
        _bestIndex = best;

        // Keep a copy of the best ever seen, replaced only by a strictly better one.
        double violation = _violations[best], score = _scores[best];
        if (_hasBest && !(violation != _bestViolation ? violation < _bestViolation : score > _bestScore)) return;
        _current.CopyTo(best, _bestStore, 0);
        (_bestScore, _bestViolation, _hasBest, _bestGeneration) = (score, violation, true, Generation);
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
        int chunkSize = ChunkSize(count, _runner.Degree, ticksPerIndividual);
        // A single chunk runs on this thread only.
        long busy = _runner.Run(start, end, chunkSize, body);
        ticksPerIndividual = Math.Max((double)busy / count, double.Epsilon);
    }

    /// <summary>
    /// Individuals per chunk. Cheap individuals are grouped (up to <see cref="GroupedChunkSize"/>) so that handing out a
    /// chunk stays negligible; slow ones are handed out in small chunks, down to one, so every thread stays busy.
    /// Individuals have their own <see cref="Rng"/>, so the size never affects results.
    /// </summary>
    /// <param name="count">Individuals to hand out.</param>
    /// <param name="degree">Threads that share them.</param>
    /// <param name="ticksPerIndividual">Thread time per individual in the last generation, in Stopwatch ticks; 0 when not measured yet.</param>
    internal static int ChunkSize(int count, int degree, double ticksPerIndividual)
    {
        // The initial population: assume slow individuals, but never hand out more than about 1024 chunks.
        if (ticksPerIndividual <= 0) return Math.Clamp(count / 1024, 1, MaxChunkSize);
        double ticksPerMicrosecond = Stopwatch.Frequency / 1e6;
        int min = (int)Math.Clamp(Math.Ceiling(MinChunkMicroseconds * ticksPerMicrosecond / ticksPerIndividual), 1, GroupedChunkSize);
        int max = (int)Math.Clamp(MaxChunkMicroseconds * ticksPerMicrosecond / ticksPerIndividual, min, MaxChunkSize);
        return Math.Clamp(count / (degree * TargetChunksPerThread), min, max);
    }
}

/// <summary>Why a <c>Run</c> of <see cref="GeneticAlgorithm{TGenome}"/> ended.</summary>
public enum StopReason
{
    /// <summary>The stop condition returned true.</summary>
    Condition,
    /// <summary>The cancellation token was cancelled.</summary>
    Canceled,
    /// <summary><see cref="GaOptions.MaxDuration"/> was used up.</summary>
    MaxDuration,
    /// <summary>The requested number of generations was run.</summary>
    MaxGenerations,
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
    private long _busyTicks;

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

    /// <returns>Time spent in <paramref name="body"/>, summed over the threads, in Stopwatch ticks.</returns>
    public long Run(int start, int end, int chunkSize, Action<int, int> body)
    {
        int chunks = (end - start + chunkSize - 1) / chunkSize;
        int workerCount = Math.Min(chunks - 1, _workers.Length);
        if (workerCount <= 0)
        {
            long started = Stopwatch.GetTimestamp();
            body(start, end);
            return Stopwatch.GetTimestamp() - started;
        }

        _body = body;
        _start = start;
        _end = end;
        _chunkSize = chunkSize;
        _chunks = chunks;
        _nextChunk = 0;
        _exception = null;
        _busyTicks = 0;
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
        return _busyTicks;
    }

    private void DrainChunks(bool isCaller)
    {
        var body = _body!;
        int start = _start, end = _end, chunkSize = _chunkSize, chunks = _chunks;
        long started = Stopwatch.GetTimestamp(); // two readings per thread and generation, not per chunk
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
            Interlocked.Add(ref _busyTicks, Stopwatch.GetTimestamp() - started);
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
