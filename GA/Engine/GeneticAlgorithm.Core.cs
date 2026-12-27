
namespace GA;

/// <summary>
/// GA with configurable parent selection (<see cref="Selection"/>), elitism and replacement (<see cref="Replacement"/>). Parents and
/// children live in two flat <see cref="PopulationStorage"/> buffers, which generational replacement swaps every generation.
/// </summary>
/// <remarks>
/// The engine is generic only over the genome (a value type, so the JIT specialises everything
/// that touches genes). The problem is called through <see cref="IProblem{TGenome}"/> once per chunk.
/// </remarks>
public partial class GeneticAlgorithm<TGenome> : IEvolutionEngine, IEngineLoop
    where TGenome : IGenome<TGenome>, allows ref struct
{

    private readonly IProblem<TGenome> _problem;
    private readonly GenomeShape? _shape;          // the layout of genomes with genes sized at run time; null for the others
    private readonly int _geneCount;
    private readonly bool _minimize;
    private readonly bool _constrained;
    private readonly ulong _seed;
    private readonly IRate _rate;
    private float _mutationRate;
    private readonly Selector _selector;
    private readonly PopulationRanking _ranking;
    private GeometricSkip _mutationSkip;
    private readonly int[] _elite;
    private readonly Action<int, int> _initRange;
    private readonly Action<int, int> _breedRange;
    private readonly ParallelChunkRunner? _runner;

    private PopulationStorage _current;
    private PopulationStorage _next;
    private double[] _scores;
    private double[] _nextScores;
    private double[]? _statsScratch;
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
    private readonly int _hashedParents;            // with Replacement.Plus the parents come first in the three arrays below, otherwise 0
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
        _shape = TGenome.IsSized ? problem.CreateShape() : null;
        PopulationStorage.CheckShape<TGenome>(_shape);
        Options = options ?? problem.CreateOptions();
        ArgumentOutOfRangeException.ThrowIfNegative(Options.MaxGenerations, nameof(GaOptions.MaxGenerations));
        ArgumentOutOfRangeException.ThrowIfLessThan(Options.PopulationSize, 1, nameof(GaOptions.PopulationSize));
        ArgumentOutOfRangeException.ThrowIfNegative(Options.EliteCount, nameof(GaOptions.EliteCount));
        ArgumentNullException.ThrowIfNull(Options.Replacement, nameof(GaOptions.Replacement));
        var plus = Options.Replacement as PlusReplacement;
        // At least one slot must be bred, otherwise the population can never change.
        if (plus is null) ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(Options.EliteCount, Options.PopulationSize, nameof(GaOptions.EliteCount));
        ArgumentNullException.ThrowIfNull(Options.Selection, nameof(GaOptions.Selection));
        if (Options.MaxDuration is TimeSpan maxDuration)
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(maxDuration, TimeSpan.Zero, nameof(GaOptions.MaxDuration));
        EngineHelpers.ThrowIfNotProbability(Options.CrossoverRate, nameof(GaOptions.CrossoverRate));
        if (Options.MaxDegreeOfParallelism is int maxDegree)
            ArgumentOutOfRangeException.ThrowIfLessThan(maxDegree, 1, nameof(GaOptions.MaxDegreeOfParallelism));

        _problem = problem;
        _minimize = problem.Goal == Goal.Minimize;
        _constrained = problem.HasConstraints;
        if (checkpoint is not null) CheckCompatible(checkpoint.Info);
        _seed = Options.Seed ?? checkpoint?.Info.Seed ?? (ulong)Random.Shared.NextInt64();
        _geneCount = _shape?.GeneCount ?? TGenome.GeneCount;
        _rate = EngineHelpers.ResolveMutationRate<TGenome>(Options.MutationRate, null, _shape, _geneCount);
        _mutationRate = float.NaN; // differs from every valid rate
        UpdateMutationRate();
        _elite = plus is null ? new int[Options.EliteCount] : [];

        int n = Options.PopulationSize;
        int bred = plus?.Children ?? n; // slots of _next: the elite and the children
        _current = PopulationStorage.For<TGenome>(n, _shape);
        _next = PopulationStorage.For<TGenome>(bred, _shape);
        _scores = new double[n];
        _nextScores = new double[bred];
        _violations = _constrained ? new double[n] : [];
        _nextViolations = _constrained ? new double[bred] : [];
        if (!_constrained) ZeroViolations.Ensure(Math.Max(n, bred));
        _parentA = Options.SkipUnchangedChildren ? new int[bred] : [];
        _parentB = Options.SkipUnchangedChildren ? new int[bred] : [];
        _bestStore = PopulationStorage.For<TGenome>(1, _shape);
        _ranking = new PopulationRanking(_constrained);
        if (plus is not null)
        {
            _childRanking = new PopulationRanking(_constrained);
            _childRanking.EnsureCapacity(bred);
            if (Math.Min(n, bred) > FewChildren) _ranking.EnsureCapacity(n);
        }
        _selector = Options.Selection.CreateSelector(new SelectionSetup(n, bred - _elite.Length, _constrained, Options.MaxGenerations))
            ?? throw new ArgumentException("CreateSelector returned null.", nameof(GaOptions.Selection));
        _initRange = InitRange;
        _breedRange = BreedRange;
        _evaluateRange = EvaluateChildren;
        _mutateDuplicatesRange = MutateDuplicatesRange;
        _hashedParents = plus is not null && Options.MutateDuplicates ? n : 0;
        int hashed = Options.MutateDuplicates ? checked(_hashedParents + bred) : 0;
        _hashes = new ulong[hashed];
        _duplicateOf = new int[hashed];
        _hashTable = hashed > 0 ? new int[BitOperations.RoundUpToPowerOf2((uint)hashed * 2)] : [];
        _runner = EngineHelpers.CreateRunner(Options.Parallel, Options.MaxDegreeOfParallelism);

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

    /// <summary>The sizes of a genome with genes sized at run time, from the problem's [Shape] method; null for the others.</summary>
    public GenomeShape? Shape => _shape;
    public int PopulationSize => _scores.Length;

    /// <summary>
    /// Children bred by every <see cref="Step"/>: the population without the elite, or the children of <see cref="GA.Replacement.Plus"/>.
    /// At most this many fitness evaluations per generation.
    /// </summary>
    public int ChildrenPerGeneration => _nextScores.Length - _elite.Length;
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

    /// <summary>Index in the current population of this generation's worst individual (by feasibility first, then score).</summary>
    public int WorstIndex => PopulationStatsCalculator.FindWorstIndex(_scores, _violations, _constrained);

    /// <summary>Returns true when individual <paramref name="a"/> strictly beats <paramref name="b"/> under the problem's goal and constraints.</summary>
    public bool IsBetter(int a, int b)
    {
        double sa = _scores[a], sb = _scores[b];
        if (!_constrained) return SelectionMath.IsBetterScore(sa, sb);
        return SelectionMath.IsBetterPair(sa, _violations[a], sb, _violations[b]);
    }

    /// <summary>Summary fitness and feasibility statistics of the current generation.</summary>
    public PopulationStats GetStats()
        => PopulationStatsCalculator.Compute(_scores, _violations, _minimize, _constrained, ref _statsScratch);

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
        => new(_bestStore.CopyRecordBytes(0), _shape, BestFitness, _bestViolation);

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
    public double GetViolation(int index)
    {
        if (!_constrained)
        {
            _ = _scores[index];
            return 0;
        }
        return _violations[index];
    }

    /// <summary>Canonical scores (higher is better) of the current population.</summary>
    public ReadOnlySpan<double> Scores => _scores;

    /// <summary>Total constraint violations (0 = feasible) of the current population.</summary>
    public ReadOnlySpan<double> Violations => _constrained ? _violations : ZeroViolations.Get(_scores.Length);

    internal double BestCanonicalScore => _bestScore;
    internal int BestGeneration => _bestGeneration;
    internal bool Minimize => _minimize;
    internal bool Constrained => _constrained;

    internal void CopyBestTo(PopulationStorage destination, int destinationIndex)
        => _bestStore.CopyTo<TGenome>(0, destination, destinationIndex);
}

internal static class ZeroViolations
{
    private static double[] _zeros = [];

    public static void Ensure(int length)
    {
        if (Volatile.Read(ref _zeros).Length >= length) return;
        int target = (int)Math.Min(Array.MaxLength, (long)BitOperations.RoundUpToPowerOf2((uint)Math.Max(length, 64)));
        if (target < length) target = length;
        while (true)
        {
            var current = Volatile.Read(ref _zeros);
            if (current.Length >= length) return;
            if (Interlocked.CompareExchange(ref _zeros, new double[target], current) == current) return;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ReadOnlySpan<double> Get(int length) => Volatile.Read(ref _zeros).AsSpan(0, length);
}
