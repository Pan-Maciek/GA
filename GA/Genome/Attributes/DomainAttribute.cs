namespace GA;

/// <summary>
/// The domain of a <see cref="GeneAttribute"/> or <see cref="BinaryGeneAttribute"/>: every scalar of the
/// gene stays in [<see cref="Min"/>, <see cref="Max"/>] (both inclusive), e.g.
/// <c>[Gene(Length = 20), Domain(-5.12, 5.12)]</c>.
/// </summary>
/// <remarks>
/// Optional for <c>float</c> and <c>double</c> genes, which default to [-1, 1].
/// Required for integer genes: there is no sensible default range for counts, indices or choices.
/// </remarks>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Parameter, Inherited = false)]
public sealed class DomainAttribute(double min, double max) : Attribute
{
    /// <summary>Whole bounds, exact over the whole range of <c>long</c> (a <c>double</c> is exact only up to 2^53).</summary>
    public DomainAttribute(long min, long max) : this((double)min, (double)max) { }

    /// <summary>Whole bounds above <c>long.MaxValue</c>, for <c>ulong</c> genes.</summary>
    public DomainAttribute(ulong min, ulong max) : this((double)min, (double)max) { }

    /// <summary>Lower bound of every scalar in the gene. Rounded beyond 2^53; generated code uses the exact value.</summary>
    public double Min { get; } = min;
    /// <summary>Upper bound of every scalar in the gene. Rounded beyond 2^53; generated code uses the exact value.</summary>
    public double Max { get; } = max;
}
