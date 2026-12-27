namespace GA;

/// <summary>Configuration for <see cref="DifferentialEvolution{TGenome}"/>.</summary>
public sealed record DeOptions
{
    /// <summary>
    /// Number of target vectors in the population (at least 4). When null, defaults to half of the problem's
    /// recommended <see cref="GaOptions.PopulationSize"/>, clamped to [20, 100].
    /// </summary>
    public int? PopulationSize { get; init; }

    /// <summary>
    /// Optional minimum population size for L-SHADE Linear Population Size Reduction (Tanabe &amp; Fukunaga 2014).
    /// When set (in <c>[4, PopulationSize]</c>), the population shrinks linearly across <see cref="MaxEvaluations"/>
    /// (or <c>PopulationSize * MaxGenerations</c> when unset), dropping the worst individuals each time the schedule steps down.
    /// </summary>
    public int? MinPopulationSize { get; init; }

    /// <summary>
    /// Optional evaluation budget used by L-SHADE population reduction when <see cref="MinPopulationSize"/> is set.
    /// Defaults to <c>(long)PopulationSize * MaxGenerations</c> (at least <c>PopulationSize</c>).
    /// </summary>
    public long? MaxEvaluations { get; init; }

    /// <summary>Differential mutation strategy. Defaults to <see cref="DeStrategy.CurrentToPBest1"/>.</summary>
    public DeStrategy Strategy { get; init; } = DeStrategy.CurrentToPBest1;

    /// <summary>
    /// Fixed differential scale factor F in (0, 2]. When null (the default), SHADE success-history adaptation draws F
    /// per individual from a Cauchy distribution centered on historical successful values.
    /// </summary>
    public float? ScaleFactor { get; init; }

    /// <summary>
    /// Fixed binomial crossover rate CR in [0, 1]. When null (the default), SHADE success-history adaptation draws CR
    /// per individual from a normal distribution centered on historical successful values.
    /// </summary>
    public float? CrossoverRate { get; init; }

    /// <summary>
    /// Top population fraction used by <see cref="DeStrategy.CurrentToPBest1"/>. When null (the default), each trial
    /// samples p uniformly in [2/N, 0.2] as in SHADE. When specified, must be in (0, 1].
    /// </summary>
    public float? PBestFraction { get; init; }

    /// <summary>
    /// Capacity of the external archive of replaced parents used as candidates for <c>x_r2</c>. Defaults to the
    /// population size when null; set to 0 to disable the archive.
    /// </summary>
    public int? ArchiveSize { get; init; }

    /// <summary>Number of historical memory slots for SHADE adaptation (at least 1). Default 6.</summary>
    public int MemorySize { get; init; } = 6;

    /// <summary>Seed for reproducible runs. Random when null.</summary>
    public ulong? Seed { get; init; }

    /// <summary>Whether trial generation, repair and evaluation run in parallel across threads. Default true.</summary>
    public bool Parallel { get; init; } = true;

    /// <summary>Maximum number of threads used when <see cref="Parallel"/> is true. Defaults to <see cref="Environment.ProcessorCount"/>.</summary>
    public int? MaxDegreeOfParallelism { get; init; }

    /// <summary>Generation budget used by parameterless <c>Run</c> overloads. Defaults to the problem's recommended <see cref="GaOptions.MaxGenerations"/>.</summary>
    public int? MaxGenerations { get; init; }

    /// <summary>Wall-clock time budget for <c>Run</c> overloads; null means no limit.</summary>
    public TimeSpan? MaxDuration { get; init; }
}
