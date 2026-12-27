namespace GA;

/// <summary>Configuration for <see cref="MapElites{TGenome}"/>.</summary>
public sealed record MapElitesOptions
{
    /// <summary>
    /// Number of offspring bred and evaluated per <see cref="MapElites{TGenome}.Step"/> (at least 1). When null,
    /// defaults to the problem's recommended <see cref="GaOptions.PopulationSize"/> (clamped to at least 16).
    /// </summary>
    public int? BatchSize { get; init; }

    /// <summary>
    /// Number of random individuals evaluated in the constructor to seed the archive (at least 1). When null,
    /// defaults to <c>2 * BatchSize</c>.
    /// </summary>
    public int? InitialPopulationSize { get; init; }

    /// <summary>
    /// Optional per-axis bin counts overriding each <see cref="DescriptorAttribute.Bins"/> default. When specified,
    /// its length must equal <see cref="IQualityDiversityProblem{TGenome}.DescriptorCount"/> and every entry must be at least 1.
    /// </summary>
    public int[]? Bins { get; init; }

    /// <summary>
    /// Whether descriptor values outside <c>[Min, Max]</c> are clamped to the boundary bin (true, default) or
    /// discarded without entering the archive (false). NaN descriptors are always discarded.
    /// </summary>
    public bool ClampDescriptors { get; init; } = true;

    /// <summary>Probability of crossing two random archive elites instead of cloning one, in [0, 1]. Default 0.5.</summary>
    public float CrossoverRate { get; init; } = 0.5f;

    /// <summary>Mutation rate schedule. When null, uses the problem or genome's recommended rate.</summary>
    public IRate? MutationRate { get; init; }

    /// <summary>Seed for reproducible runs. Random when null.</summary>
    public ulong? Seed { get; init; }

    /// <summary>Whether batch breeding, repair and evaluation run in parallel across threads. Default true.</summary>
    public bool Parallel { get; init; } = true;

    /// <summary>Maximum number of threads used when <see cref="Parallel"/> is true. Defaults to <see cref="Environment.ProcessorCount"/>.</summary>
    public int? MaxDegreeOfParallelism { get; init; }

    /// <summary>Generation (batch) budget used by parameterless <c>Run</c> overloads. Defaults to the problem's recommended <see cref="GaOptions.MaxGenerations"/>.</summary>
    public int? MaxGenerations { get; init; }

    /// <summary>Wall-clock time budget for <c>Run</c> overloads; null means no limit.</summary>
    public TimeSpan? MaxDuration { get; init; }
}
