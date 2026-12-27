namespace GA;

/// <summary>
/// Scores genomes. Implemented by the source generator for every <see cref="ProblemAttribute"/> class,
/// once per genome type it has a <see cref="FitnessAttribute"/> or <see cref="EvaluateAttribute"/> method for.
/// </summary>
/// <remarks>
/// <see cref="Evaluate(PopulationStorage, Span{double}, Span{double}, int, int)"/> is called once per chunk of individuals (not once per individual), so the
/// interface dispatch is amortised and the generated loop calls the fitness method directly.
/// It runs on several threads at once: implementations must be safe for concurrent reads.
/// </remarks>
public interface IProblem<TGenome>
    where TGenome : IGenome<TGenome>, allows ref struct
{
    Goal Goal { get; }

    /// <summary>
    /// GA parameters used when none are passed to the engine. Generated problems route this through
    /// their <see cref="OptionsAttribute"/> method; by default it is the genome's recommendation.
    /// </summary>
    GaOptions CreateOptions() => CreateShape() is { } shape ? shape.RecommendedOptions : TGenome.RecommendedOptions;

    /// <summary>
    /// The sizes of a genome with genes sized at run time (<c>[Gene(Length = Gene.Runtime)]</c>): the engine calls it once and
    /// lays out the population by it. Generated problems call their <see cref="ShapeAttribute"/> method; null for genomes
    /// without such genes.
    /// </summary>
    GenomeShape? CreateShape() => null;

    /// <summary>
    /// Writes canonical scores (higher is better, NaN mapped to -∞) of individuals
    /// [<paramref name="start"/>, <paramref name="end"/>) into <paramref name="scores"/>.
    /// </summary>
    void Evaluate(PopulationStorage population, Span<double> scores, int start, int end);

    /// <summary>Whether <see cref="EvaluateConstraints"/> can report violations; false skips constraint handling.</summary>
    bool HasConstraints => false;

    /// <summary>
    /// Writes the total constraint violation (0 = feasible, positive = violated by that much, NaN mapped to +∞)
    /// of individuals [<paramref name="start"/>, <paramref name="end"/>) into <paramref name="violations"/>.
    /// Generated problems sum their <see cref="ConstraintAttribute"/> methods.
    /// </summary>
    void EvaluateConstraints(PopulationStorage population, Span<double> violations, int start, int end)
        => violations[start..end].Clear();

    /// <summary>
    /// What the engine calls: scores and, when <see cref="HasConstraints"/>, violations of individuals [<paramref name="start"/>,
    /// <paramref name="end"/>). By default one pass for each; override it when one computation gives both. Generated problems
    /// do that for their <see cref="EvaluateAttribute"/> method. Without constraints, <paramref name="violations"/> is left alone.
    /// </summary>
    void Evaluate(PopulationStorage population, Span<double> scores, Span<double> violations, int start, int end)
    {
        Evaluate(population, scores, start, end);
        if (HasConstraints) EvaluateConstraints(population, violations, start, end);
    }

    /// <summary>
    /// Repairs individuals [<paramref name="start"/>, <paramref name="end"/>) in place before they are evaluated.
    /// Individual <c>i</c> uses <c>new Rng(seed, stream, i)</c>, so results do not depend on how work is split
    /// between threads. Generated problems call their <see cref="RepairAttribute"/> method.
    /// </summary>
    void Repair(PopulationStorage population, int start, int end, ulong seed, ulong stream) { }

    /// <summary>
    /// Creates individuals [<paramref name="start"/>, <paramref name="end"/>) of the initial population, before
    /// <see cref="Initialize"/>. Individual <c>i</c> uses <c>new Rng(seed, stream, i)</c>. Calls <see cref="IGenome{TSelf}.Randomize"/>;
    /// generated problems with a <see cref="RandomAttribute"/> method call that instead.
    /// </summary>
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

    /// <summary>
    /// Seeds individuals [<paramref name="start"/>, <paramref name="end"/>) of the initial population after they were
    /// randomized and before they are repaired. Individual <c>i</c> uses <c>new Rng(seed, stream, i)</c>.
    /// Generated problems call their <see cref="InitializeAttribute"/> method.
    /// </summary>
    void Initialize(PopulationStorage population, int start, int end, ulong seed, ulong stream) { }

    /// <summary>Whether the problem declares a <see cref="MutationAttribute"/> method for <typeparamref name="TGenome"/>.</summary>
    bool HasProblemMutation => false;

    /// <summary>Whether the problem's <see cref="MutationAttribute"/> method replaces <see cref="IGenome{TSelf}.Mutate(TSelf, float, ref Rng)"/> instead of running after it.</summary>
    bool ReplaceGenomeMutation => false;

    /// <summary>
    /// Applies the problem's <see cref="MutationAttribute"/> method to newly bred individuals [<paramref name="start"/>, <paramref name="end"/>)
    /// in place, before <see cref="Repair"/>. Individual <c>i</c> uses <c>new Rng(seed, stream, i)</c>.
    /// </summary>
    void Mutate(PopulationStorage population, int start, int end, float rate, ulong seed, ulong stream) { }

    /// <summary>Whether the problem declares a <see cref="CrossoverAttribute"/> method for <typeparamref name="TGenome"/>.</summary>
    bool HasProblemCrossover => false;

    /// <summary>
    /// Combines parents <paramref name="parentA"/> and <paramref name="parentB"/> from <paramref name="parents"/>
    /// into <paramref name="childIndex"/> of <paramref name="children"/> using the problem's <see cref="CrossoverAttribute"/> method.
    /// </summary>
    void Crossover(PopulationStorage parents, int parentA, int parentB, PopulationStorage children, int childIndex, ref Rng rng)
        => TGenome.Crossover(parents.ViewUnchecked<TGenome>(parentA), parents.ViewUnchecked<TGenome>(parentB), children.ViewUnchecked<TGenome>(childIndex), ref rng);
}
