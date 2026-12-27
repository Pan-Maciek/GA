namespace GA;

/// <summary>How <see cref="MapElites{TGenome}"/> chooses parent elites from the archive when breeding each batch.</summary>
public enum MapElitesSelection
{
    /// <summary>Uniformly samples across all occupied archive cells (classic MAP-Elites).</summary>
    Uniform,

    /// <summary>
    /// On constrained problems, draws parents from feasible archive cells with probability
    /// <see cref="MapElitesOptions.FeasibleSelectionProbability"/> (default 0.9) once at least one feasible elite exists,
    /// avoiding spending most offspring breeding from colliding elites on tight obstacle fields.
    /// </summary>
    FeasiblePriority,

    /// <summary>
    /// Curiosity-driven sampling (Cully &amp; Demiris 2018): favors elites whose offspring recently discovered new niches
    /// or improved existing cells (+1 on archive acceptance, -0.5 floored at 0 on rejection).
    /// </summary>
    Curiosity,
}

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
    /// Optional per-axis <c>(Min, Max)</c> bounds overriding each <see cref="DescriptorAttribute"/> range at run time.
    /// When specified, its length must equal <see cref="IQualityDiversityProblem{TGenome}.DescriptorCount"/> and every
    /// pair must have finite bounds with <c>Min &lt; Max</c>.
    /// </summary>
    public (double Min, double Max)[]? DescriptorBounds { get; init; }

    /// <summary>
    /// Whether descriptor values outside <c>[Min, Max]</c> are clamped to the boundary bin (true, default) or
    /// discarded without entering the archive (false). NaN descriptors are always discarded.
    /// </summary>
    public bool ClampDescriptors { get; init; } = true;

    /// <summary>How parents are sampled from the occupied archive cells. Defaults to <see cref="MapElitesSelection.Uniform"/>.</summary>
    public MapElitesSelection Selection { get; init; } = MapElitesSelection.Uniform;

    /// <summary>
    /// Probability in [0, 1] of sampling parents exclusively from feasible cells when
    /// <see cref="Selection"/> is <see cref="MapElitesSelection.FeasiblePriority"/> and feasible elites exist. Default 0.9.
    /// </summary>
    public float FeasibleSelectionProbability { get; init; } = 0.9f;

    /// <summary>
    /// Optional Iso+LineDD directional variation scale (<c>sigma_2</c>, Vassiliades &amp; Mouret 2018) in (0, 2].
    /// When set (e.g. 0.2), crossover steps perturb parent A along the difference vector <c>(B - A) * N(0, sigma_2)</c>
    /// via SIMD-accelerated <c>DifferentialRecombine</c> before applying standard mutation. When null (default), uses
    /// the genome's declared crossover operator.
    /// </summary>
    public float? LineVariation { get; init; }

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
