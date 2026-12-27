namespace GA;

/// <summary>Shared RNG stream constants so all engines keep breeding, repair, initialization, and injection streams disjoint.</summary>
internal static class RngStreams
{
    public const ulong Randomize = ulong.MaxValue;
    public const ulong Initialize = 1UL << 63;
    public const ulong Archive = (1UL << 62) + 1;
    public const ulong CmaRestart = (1UL << 62) + 2;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong Repair(int generation) => ulong.MaxValue - 1 - (ulong)generation;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong Duplicate(int generation, int round, int duplicateRounds)
        => (1UL << 62) + (ulong)generation * (ulong)(2 * duplicateRounds) + (ulong)round * 2;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong Inject(int generation) => (1UL << 61) + (ulong)generation;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong Inject(int generation, int count) => (1UL << 61) + ((ulong)generation << 20) + (ulong)count;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong FallbackRandom(int generation) => (1UL << 62) + (ulong)generation;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong ProblemMutate(int generation) => (1UL << 60) + (ulong)generation;
}

/// <summary>Common run-loop contract shared by all iterative engines.</summary>
internal interface IEngineLoop
{
    TimeSpan? MaxDuration { get; }
    long ElapsedTicks { get; }
    void Step();
}

/// <summary>Non-generic plumbing shared by GeneticAlgorithm, DifferentialEvolution, CmaEs, Nsga2, MapElites, and IslandModel.</summary>
internal static class EngineHelpers
{
    private const int GroupedChunkSize = 16;         // cheap individuals are never handed out in smaller chunks
    private const int MaxChunkSize = 512;
    private const int TargetChunksPerThread = 4;
    private const double MinChunkMicroseconds = 50;  // slower individuals may go below GroupedChunkSize
    private const double MaxChunkMicroseconds = 500; // limits how long threads wait for the last chunk

    public static ParallelChunkRunner? CreateRunner(bool parallel, int? maxDegreeOfParallelism, int maxWorkItems = int.MaxValue)
    {
        if (!parallel) return null;
        int effectiveDegree = Math.Min(Math.Min(maxDegreeOfParallelism ?? Environment.ProcessorCount, Environment.ProcessorCount), maxWorkItems);
        return effectiveDegree > 1 ? new ParallelChunkRunner(effectiveDegree - 1) : null;
    }

    public static void ThrowIfNotProbability(float value, string paramName)
    {
        if (!(value >= 0f && value <= 1f)) // also rejects NaN
            throw new ArgumentOutOfRangeException(paramName, value, "Must be a probability in [0, 1].");
    }

    public static IRate ResolveMutationRate<TGenome>(IRate? optionRate, IRate? problemRate, GenomeShape? shape, int geneCount)
        where TGenome : IGenome<TGenome>, allows ref struct
        => optionRate
            ?? problemRate
            ?? (shape?.RecommendedOptions ?? TGenome.RecommendedOptions).MutationRate
            ?? Rate.Fixed(1f / Math.Max(1, geneCount));

    public static void UpdateMutationRate(IRate schedule, in RateContext context, string paramName, ref float currentRate, ref GeometricSkip skip)
    {
        float rate = schedule.Get(in context);
        ThrowIfNotProbability(rate, paramName);
        if (rate == currentRate) return;
        currentRate = rate;
        skip = new GeometricSkip(rate);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void ForRange(ParallelChunkRunner? runner, int start, int end, Action<int, int> body, ref double ticksPerIndividual)
    {
        int count = end - start;
        if (count <= 0) return;
        if (runner is null)
        {
            body(start, end);
            return;
        }
        int chunkSize = ChunkSize(count, runner.Degree, ticksPerIndividual);
        long busy = runner.Run(start, end, chunkSize, body);
        ticksPerIndividual = Math.Max((double)busy / count, double.Epsilon);
    }

    /// <summary>
    /// Individuals per chunk. Cheap individuals are grouped (up to <see cref="GroupedChunkSize"/>) so that handing out a
    /// chunk stays negligible; slow ones are handed out in small chunks, down to one, so every thread stays busy.
    /// Individuals have their own <see cref="Rng"/>, so the size never affects results.
    /// </summary>
    public static int ChunkSize(int count, int degree, double ticksPerIndividual)
    {
        // The initial population: assume slow individuals, but never hand out more than about 1024 chunks.
        if (ticksPerIndividual <= 0) return Math.Clamp(count / 1024, 1, MaxChunkSize);
        double ticksPerMicrosecond = Stopwatch.Frequency / 1e6;
        int min = (int)Math.Clamp(Math.Ceiling(MinChunkMicroseconds * ticksPerMicrosecond / ticksPerIndividual), 1, GroupedChunkSize);
        int max = (int)Math.Clamp(MaxChunkMicroseconds * ticksPerMicrosecond / ticksPerIndividual, min, MaxChunkSize);
        return Math.Clamp(count / (degree * TargetChunksPerThread), min, max);
    }

    public static StopReason Run<TEngine>(TEngine engine, int generations, Func<TEngine, bool>? stop, CancellationToken cancellationToken)
        where TEngine : class, IEngineLoop
    {
        TimeSpan? maxDuration = engine.MaxDuration;
        for (int i = 0; ; i++)
        {
            if (stop is not null && stop(engine)) return StopReason.Condition;
            if (cancellationToken.IsCancellationRequested) return StopReason.Canceled;
            if (maxDuration is TimeSpan max && engine.ElapsedTicks >= max.Ticks) return StopReason.MaxDuration;
            if (i >= generations) return StopReason.MaxGenerations;
            engine.Step();
        }
    }

    public static void InitRange<TGenome>(
        IProblem<TGenome> problem, PopulationStorage storage, double[] scores, double[] violations,
        int start, int end, ulong seed, string engine)
        where TGenome : IGenome<TGenome>, allows ref struct
    {
        try { problem.Randomize(storage, start, end, seed, RngStreams.Randomize); }
        catch (Exception ex) when (ex is not EvaluationException and not OperationCanceledException)
        { EvaluationErrors.ThrowRandomize(problem, storage, start, end, seed, RngStreams.Randomize, engine, 0, ex); }

        try { problem.Initialize(storage, start, end, seed, RngStreams.Initialize); }
        catch (Exception ex) when (ex is not EvaluationException and not OperationCanceledException)
        { EvaluationErrors.ThrowInitialize(problem, storage, start, end, seed, RngStreams.Initialize, engine, 0, ex); }

        try { problem.Repair(storage, start, end, seed, RngStreams.Repair(0)); }
        catch (Exception ex) when (ex is not EvaluationException and not OperationCanceledException)
        { EvaluationErrors.ThrowRepair(problem, storage, start, end, seed, RngStreams.Repair(0), engine, 0, ex); }

        try { problem.Evaluate(storage, scores, violations, start, end); }
        catch (Exception ex) when (ex is not EvaluationException and not OperationCanceledException)
        { EvaluationErrors.ThrowEvaluate(problem, storage, scores, violations, start, end, engine, 0, seed, ex); }
    }
}
