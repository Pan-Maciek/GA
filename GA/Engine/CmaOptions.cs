namespace GA;

/// <summary>Configuration for <see cref="CmaEs{TGenome}"/>.</summary>
public sealed record CmaOptions
{
    /// <summary>
    /// λ, the individuals sampled per generation (at least 4). Null means 4 + ⌊3 ln n⌋ for n numbers. That is small: when the fitness
    /// is slow, use at least as many as there are threads. More individuals search more globally and cope better with noise.
    /// </summary>
    public int? PopulationSize { get; init; }

    /// <summary>
    /// The first step size σ, as a fraction of every gene's domain, in (0, 1]. Default 0.3, which covers the whole domain. Use
    /// a smaller one to refine a solution given by an <c>[Initialize]</c> method.
    /// </summary>
    public double InitialStepSize { get; init; } = 0.3;

    /// <summary>
    /// Whether the search starts again from a random point once it has converged (the default), with a population
    /// <see cref="PopulationGrowth"/> times as large. <c>Best</c> is kept. When false, stop the run yourself with
    /// <see cref="CmaEs{TGenome}.HasConverged"/>; further generations hardly change anything.
    /// </summary>
    public bool Restart { get; init; } = true;

    /// <summary>
    /// How much the population grows at each restart, in [1, 10]. The default 2 (IPOP-CMA-ES) makes every restart search
    /// more globally. It stops growing at 512 times the first population.
    /// </summary>
    public double PopulationGrowth { get; init; } = 2;

    /// <summary>Seed for reproducible runs. Random when null.</summary>
    public ulong? Seed { get; init; }

    /// <summary>Whether sampling, repair and evaluation run in parallel across threads. Default true.</summary>
    public bool Parallel { get; init; } = true;

    /// <summary>Maximum number of threads used when <see cref="Parallel"/> is true. Defaults to <see cref="Environment.ProcessorCount"/>.</summary>
    public int? MaxDegreeOfParallelism { get; init; }

    /// <summary>Generation budget used by parameterless <c>Run</c> overloads. Defaults to the problem's recommended <see cref="GaOptions.MaxGenerations"/>.</summary>
    public int? MaxGenerations { get; init; }

    /// <summary>Wall-clock time budget for <c>Run</c> overloads; null means no limit.</summary>
    public TimeSpan? MaxDuration { get; init; }
}
