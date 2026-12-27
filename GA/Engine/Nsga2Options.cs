namespace GA;

/// <summary>Configuration for <see cref="Nsga2{TGenome}"/>.</summary>
public sealed record Nsga2Options
{
    /// <summary>
    /// Number of individuals in the population (at least 2). When null, defaults to the problem's recommended
    /// <see cref="GaOptions.PopulationSize"/> (clamped to at least 4).
    /// </summary>
    public int? PopulationSize { get; init; }

    /// <summary>Probability of applying crossover to a pair of parents, in [0, 1]. Default 0.9.</summary>
    public float CrossoverRate { get; init; } = 0.9f;

    /// <summary>Mutation rate schedule. When null, uses the problem or genome's recommended rate.</summary>
    public IRate? MutationRate { get; init; }

    /// <summary>Seed for reproducible runs. Random when null.</summary>
    public ulong? Seed { get; init; }

    /// <summary>Whether breeding, repair and evaluation run in parallel across threads. Default true.</summary>
    public bool Parallel { get; init; } = true;

    /// <summary>Maximum number of threads used when <see cref="Parallel"/> is true. Defaults to <see cref="Environment.ProcessorCount"/>.</summary>
    public int? MaxDegreeOfParallelism { get; init; }

    /// <summary>Generation budget used by parameterless <c>Run</c> overloads. Defaults to the problem's recommended <see cref="GaOptions.MaxGenerations"/>.</summary>
    public int? MaxGenerations { get; init; }

    /// <summary>Wall-clock time budget for <c>Run</c> overloads; null means no limit.</summary>
    public TimeSpan? MaxDuration { get; init; }
}
