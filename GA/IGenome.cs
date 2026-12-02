using System.ComponentModel;

namespace GA;

/// <summary>
/// Implemented by the source generator for every <see cref="GenomeAttribute"/> struct.
/// A genome is only the <em>representation</em>: a short-lived view over flat population storage
/// plus the genetic operators for it. How good a genome is is decided by an <see cref="IProblem{TGenome}"/>.
/// All members are static so the engine is fully specialised by the JIT, with no virtual calls.
/// </summary>
public interface IGenome<TSelf>
    where TSelf : IGenome<TSelf>, allows ref struct
{
    /// <summary>
    /// Size in bytes of one individual's record, a multiple of 8. Only the generated code knows what is inside
    /// a record (which gene sits at which offset); to the engine it is just this many bytes.
    /// </summary>
    static abstract int RecordSize { get; }

    /// <summary>Number of independently mutable units: real and integer scalars, bits of binary genes, and one per enum gene.</summary>
    static abstract int GeneCount { get; }

    /// <summary>
    /// Changes whenever saved records would be read differently: a gene's name, type, position, domain or encoding. Checkpoints
    /// store it, so one of an older version of the genome is rejected. Operators are not part of it. 0 = only <see cref="RecordSize"/> is compared.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    static virtual ulong LayoutHash => 0;

    /// <summary>
    /// GA parameters the generator derived from this genome's complexity (number of decision
    /// variables and mutable units). See the generated remarks for how each value was chosen.
    /// </summary>
    static abstract GaOptions RecommendedOptions { get; }

    /// <summary>
    /// Creates a view over one genome's record: <see cref="RecordSize"/> bytes starting at <paramref name="record"/>,
    /// 8-byte aligned. The view reads the genes at fixed offsets without bounds checks, so the record must be that large.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    static abstract TSelf Create(ref byte record);

    /// <summary>Copies every gene of <paramref name="source"/> to <paramref name="destination"/>. Only needed by <see cref="GeneticAlgorithm{TGenome}.Inject"/> and <see cref="GeneticAlgorithm{TGenome}.Replace"/>.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    static virtual void Copy(TSelf source, TSelf destination)
        => throw new NotSupportedException("This hand-written genome must implement IGenome<TSelf>.Copy to be injected into a population.");

    /// <summary>Fills every gene with a uniform random value from its domain.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    static abstract void Randomize(TSelf genome, ref Rng rng);

    /// <summary>Mutates each scalar (or bit) independently with probability <paramref name="rate"/>.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    static abstract void Mutate(TSelf genome, float rate, ref Rng rng);

    /// <summary>Mutates each scalar (or bit) independently using a precomputed <see cref="GeometricSkip"/>.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    static virtual void Mutate(TSelf genome, GeometricSkip skip, ref Rng rng)
        => TSelf.Mutate(genome, skip.Rate, ref rng);

    /// <summary>Writes a child of <paramref name="a"/> and <paramref name="b"/> into <paramref name="child"/>.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    static abstract void Crossover(TSelf a, TSelf b, TSelf child, ref Rng rng);
}

/// <summary>
/// A genome that declares its own <see cref="FitnessAttribute"/> method: a shortcut for problems
/// that need no data. The generator wraps that method in <see cref="DefaultProblem"/>.
/// </summary>
public interface ISelfEvaluatingGenome<TSelf> : IGenome<TSelf>
    where TSelf : ISelfEvaluatingGenome<TSelf>, allows ref struct
{
    static abstract IProblem<TSelf> DefaultProblem { get; }
}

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
    GaOptions CreateOptions() => TGenome.RecommendedOptions;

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
    /// Seeds individuals [<paramref name="start"/>, <paramref name="end"/>) of the initial population after they were
    /// randomized and before they are repaired. Individual <c>i</c> uses <c>new Rng(seed, stream, i)</c>.
    /// Generated problems call their <see cref="InitializeAttribute"/> method.
    /// </summary>
    void Initialize(PopulationStorage population, int start, int end, ulong seed, ulong stream) { }
}

/// <summary>Custom mutation operator, used with <see cref="MutationAttribute{TOperator}"/>.</summary>
public interface IMutation<T> where T : unmanaged
{
    static abstract void Mutate(Span<T> genes, T min, T max, float rate, ref Rng rng);
}

/// <summary>Custom crossover operator, used with <see cref="CrossoverAttribute{TOperator}"/>.</summary>
public interface ICrossover<T> where T : unmanaged
{
    static abstract void Crossover(ReadOnlySpan<T> a, ReadOnlySpan<T> b, Span<T> child, T min, T max, ref Rng rng);
}
