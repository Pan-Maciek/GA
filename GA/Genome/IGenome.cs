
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

    /// <summary>
    /// True when some genes are sized at run time (<c>[Gene(Length = Gene.Runtime)]</c>): the record size, gene count,
    /// recommended options and layout hash then come from a <see cref="GenomeShape"/> of type <see cref="ShapeType"/>, and
    /// views are created with <see cref="Create(ref byte, GenomeShape?)"/>. A constant, so the JIT removes the branches on it.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    static virtual bool IsSized => false;

    /// <summary>The generated <c>Shape</c> class of a genome with genes sized at run time; null for the others.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    static virtual Type? ShapeType => null;

    /// <summary>
    /// Like <see cref="Create(ref byte)"/>, for a record laid out by <paramref name="shape"/>: the shape the population was
    /// created with, which must be of type <see cref="ShapeType"/>. Genomes that are not <see cref="IsSized"/> ignore it.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    static virtual TSelf Create(ref byte record, GenomeShape? shape) => TSelf.Create(ref record);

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

    /// <summary>Formats this genome view for diagnostics (satisfied automatically by <see cref="object.ToString"/> or the generated override).</summary>
    string? ToString();

    /// <summary>
    /// Writes a Differential Evolution trial individual into <paramref name="trial"/> from <paramref name="target"/>,
    /// <paramref name="baseDonor"/>, <paramref name="diffA"/> and <paramref name="diffB"/>.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    static virtual void DifferentialRecombine(
        TSelf target, TSelf baseDonor, TSelf diffA, TSelf diffB, TSelf trial,
        float scaleFactor, float crossoverRate, bool currentToBase, ref Rng rng)
        => throw new NotSupportedException("This hand-written genome must implement IGenome<TSelf>.DifferentialRecombine to be used with DifferentialEvolution.");
}
