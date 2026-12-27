namespace GA;

/// <summary>
/// A genome made of real numbers only (<c>float</c> and <c>double</c> genes, also in structs and nested genomes), so a solution is a
/// point with one coordinate per number. The source generator implements it for every such genome; one with an integer, binary,
/// enum, bool, permutation or variable-length gene does not get it. Needed by <see cref="CmaEs{TGenome}"/>.
/// </summary>
/// <remarks>
/// A coordinate is the position of a number in its gene's domain: 0 = the smallest value, 1 = the largest. The order is
/// the same in every call, but not necessarily the declaration order.
/// </remarks>
public interface IRealGenome<TSelf> : IGenome<TSelf>
    where TSelf : IRealGenome<TSelf>, allows ref struct
{
    /// <summary>The number of coordinates. <paramref name="shape"/> is only needed by genomes with genes sized at run time.</summary>
    static abstract int CoordinateCount(GenomeShape? shape);

    /// <summary>Writes the coordinates of <paramref name="genome"/>. A gene outside its domain gives a coordinate outside [0, 1].</summary>
    static abstract void GetCoordinates(TSelf genome, Span<double> coordinates);

    /// <summary>Sets every gene of <paramref name="genome"/>. Coordinates outside [0, 1] are clamped.</summary>
    static abstract void SetCoordinates(TSelf genome, ReadOnlySpan<double> coordinates);
}
