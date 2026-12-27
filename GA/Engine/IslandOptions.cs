namespace GA;

/// <summary>Configuration of an <see cref="IslandModel{TGenome}"/>.</summary>
public sealed record IslandOptions
{
    /// <summary>Number of islands. Must be at least 1; migration occurs when at least 2.</summary>
    public int Count { get; init; } = 4;

    /// <summary>
    /// Generations between automatic migration rounds. Must be non-negative; 0 disables automatic migration
    /// (independent multi-start islands, or manual calls to <see cref="IslandModel{TGenome}.Migrate"/>).
    /// </summary>
    public int MigrationInterval { get; init; } = 25;

    /// <summary>Number of top individuals sent along each migration link. Must be at least 1.</summary>
    public int MigrantCount { get; init; } = 1;

    /// <summary>How migrants are routed between islands during each migration round.</summary>
    public MigrationTopology Topology { get; init; } = MigrationTopology.Ring;

    /// <summary>Master seed used to derive deterministic per-island seeds and random migration routing. Random when null.</summary>
    public ulong? Seed { get; init; }

    /// <summary>When true, islands evolve concurrently across threads while each island runs serially. Seeded results are identical either way.</summary>
    public bool Parallel { get; init; } = true;

    /// <summary>Maximum number of threads used across islands when <see cref="Parallel"/> is true. Defaults to <see cref="Environment.ProcessorCount"/>.</summary>
    public int? MaxDegreeOfParallelism { get; init; }

    /// <summary>
    /// Default generation budget used by <see cref="IslandModel{TGenome}.Run(CancellationToken)"/> and the stop-condition overload.
    /// When null, uses the problem's default <see cref="GaOptions.MaxGenerations"/>.
    /// </summary>
    public int? MaxGenerations { get; init; }

    /// <summary>
    /// Time budget of the island model; null (the default) means no limit. Checked before each generation by <c>Run</c>.
    /// Must be positive when specified.
    /// </summary>
    public TimeSpan? MaxDuration { get; init; }
}
