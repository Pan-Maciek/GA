namespace GA;

/// <summary>
/// Scores genomes on two or more objectives. Implemented by the source generator for every
/// <see cref="ProblemAttribute"/> class whose <see cref="EvaluateAttribute"/> method returns a struct with
/// <see cref="ObjectiveAttribute"/> members.
/// </summary>
/// <remarks>
/// Objective scores are laid out row-major in <c>scores</c>: individual <c>i</c>, objective <c>m</c>
/// lives at <c>scores[i * ObjectiveCount + m]</c>, canonicalised so higher is always better (minimised objectives
/// are negated; NaN is mapped to negative infinity). Implementations run on several threads at once and must be
/// safe for concurrent reads.
/// </remarks>
public interface IMultiObjectiveProblem<TGenome>
    where TGenome : IGenome<TGenome>, allows ref struct
{
    /// <summary>Number of objectives (at least 2).</summary>
    int ObjectiveCount { get; }

    /// <summary>Optimisation direction of each objective, in declaration order.</summary>
    ReadOnlySpan<Goal> Goals { get; }

    /// <summary>Names of each objective in declaration order, when available (generated from the result struct's members).</summary>
    ReadOnlySpan<string> ObjectiveNames => default;

    /// <summary>
    /// GA parameters used when none are passed to the engine. Generated problems route this through
    /// their <see cref="OptionsAttribute"/> method; by default it is the genome's recommendation.
    /// </summary>
    GaOptions CreateOptions() => CreateShape() is { } shape ? shape.RecommendedOptions : TGenome.RecommendedOptions;

    /// <summary>
    /// The sizes of a genome with genes sized at run time (<c>[Gene(Length = Gene.Runtime)]</c>); null for fixed-size genomes.
    /// </summary>
    GenomeShape? CreateShape() => null;

    /// <summary>Whether <see cref="EvaluateConstraints"/> can report violations; false skips constraint handling.</summary>
    bool HasConstraints => false;

    /// <summary>
    /// Writes canonical objective scores (higher is better, NaN mapped to -∞) of individuals
    /// [<paramref name="start"/>, <paramref name="end"/>) into <paramref name="scores"/> at
    /// <c>scores[i * ObjectiveCount + m]</c>.
    /// </summary>
    void Evaluate(PopulationStorage population, Span<double> scores, int start, int end);

    /// <summary>
    /// Writes the total constraint violation (0 = feasible, positive = violated by that much, NaN mapped to +∞)
    /// of individuals [<paramref name="start"/>, <paramref name="end"/>) into <paramref name="violations"/>.
    /// </summary>
    void EvaluateConstraints(PopulationStorage population, Span<double> violations, int start, int end)
        => violations[start..end].Clear();

    /// <summary>
    /// Evaluates canonical objective scores and, when <see cref="HasConstraints"/>, violations of individuals
    /// [<paramref name="start"/>, <paramref name="end"/>). Generated problems fuse both into a single call per genome.
    /// </summary>
    void Evaluate(PopulationStorage population, Span<double> scores, Span<double> violations, int start, int end)
    {
        Evaluate(population, scores, start, end);
        if (HasConstraints) EvaluateConstraints(population, violations, start, end);
    }

    /// <summary>Repairs individuals [<paramref name="start"/>, <paramref name="end"/>) in place before they are evaluated.</summary>
    void Repair(PopulationStorage population, int start, int end, ulong seed, ulong stream) { }

    /// <summary>Creates individuals [<paramref name="start"/>, <paramref name="end"/>) of the initial population, before <see cref="Initialize"/>.</summary>
    void Randomize(PopulationStorage population, int start, int end, ulong seed, ulong stream)
    {
        if (start >= end) return;
        ref byte record = ref population.RecordRange<TGenome>(start, end);
        int stride = population.Stride<TGenome>();
        var shape = population.Shape;
        ulong streamKey = Rng.StreamKey(seed, stream);
        for (int i = start; i < end; i++, record = ref Unsafe.Add(ref record, stride))
        {
            var rng = Rng.FromStreamKey(streamKey, (ulong)i);
            TGenome.Randomize(TGenome.Create(ref record, shape), ref rng);
        }
    }

    /// <summary>Seeds individuals [<paramref name="start"/>, <paramref name="end"/>) of the initial population after they were randomized and before they are repaired.</summary>
    void Initialize(PopulationStorage population, int start, int end, ulong seed, ulong stream) { }

    /// <summary>Whether the problem declares a <see cref="MutationAttribute"/> method for <typeparamref name="TGenome"/>.</summary>
    bool HasProblemMutation => false;

    /// <summary>Whether the problem's <see cref="MutationAttribute"/> method replaces <see cref="IGenome{TSelf}.Mutate(TSelf, float, ref Rng)"/> instead of running after it.</summary>
    bool ReplaceGenomeMutation => false;

    /// <summary>Applies the problem's <see cref="MutationAttribute"/> method to newly bred individuals [<paramref name="start"/>, <paramref name="end"/>) in place.</summary>
    void Mutate(PopulationStorage population, int start, int end, float rate, ulong seed, ulong stream) { }

    /// <summary>Whether the problem declares a <see cref="CrossoverAttribute"/> method for <typeparamref name="TGenome"/>.</summary>
    bool HasProblemCrossover => false;

    /// <summary>Combines parents <paramref name="parentA"/> and <paramref name="parentB"/> into <paramref name="childIndex"/> using the problem's <see cref="CrossoverAttribute"/> method.</summary>
    void Crossover(PopulationStorage parents, int parentA, int parentB, PopulationStorage children, int childIndex, ref Rng rng)
        => TGenome.Crossover(parents.ViewUnchecked<TGenome>(parentA), parents.ViewUnchecked<TGenome>(parentB), children.ViewUnchecked<TGenome>(childIndex), ref rng);
}
