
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
