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

    /// <summary>Number of best individuals copied unchanged into the next generation. Must be less than <see cref="PopulationSize"/>. Ignored by <see cref="GA.Replacement.Plus"/>.</summary>
    public int EliteCount { get; init; } = 2;

    /// <summary>
    /// When true, a child whose genes are identical to one of its parents (after mutation and repair) takes over that
    /// parent's score and violation instead of being evaluated again. Default false. Worth it when a fitness call takes
    /// tens of microseconds or more; comparing the genes costs more than it saves when fitness is cheap. Leave it off when
    /// evaluating the same genes twice can give different results: a random fitness, or data that changes during the run.
    /// </summary>
    public bool SkipUnchangedChildren { get; init; }

    /// <summary>
    /// When true, a child with exactly the same genes as another individual of the new generation (or, with <see cref="GA.Replacement.Plus"/>, any parent) is mutated again (and
    /// repaired) before it is evaluated. Default false. Keeps diversity up and saves evaluations that would tell nothing new
    /// in genomes that converge to copies: permutations, small integer ranges, bits. Leave it off for real genes, which rarely have duplicates. Best effort:
    /// duplicates can remain when the mutation rate is tiny or 0, or when there are fewer distinct genomes than individuals.
    /// The initial population and the elite are never changed.
    /// </summary>
    public bool MutateDuplicates { get; init; }

    /// <summary>How parents are chosen: one of the methods of <see cref="GA.Selection"/>, e.g. <c>Selection.Rank(1.8)</c>, or a custom one.</summary>
    public Selection Selection { get; init; } = Selection.Tournament();

    /// <summary>
    /// Who stays in the population after a generation: <c>Replacement.Generational</c> (the default: the children and the elite)
    /// or <c>Replacement.Plus(children)</c> (the best of parents and children).
    /// </summary>
    public Replacement Replacement { get; init; } = Replacement.Generational;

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
