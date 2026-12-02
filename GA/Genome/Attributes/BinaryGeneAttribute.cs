namespace GA;

/// <summary>
/// A scalar gene stored as a fixed-point bit string. Mutated by bit flips and crossed over at
/// bit granularity. Property shape: <c>partial T Name { get; set; }</c> where T is float, double or an integer type up to 64 bits.
/// The encoded range is set with <see cref="DomainAttribute"/>.
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class BinaryGeneAttribute : Attribute
{
    /// <summary>Number of bits (1-52, or 1-64 for long and ulong). Defaults to 16 for reals and the minimum needed for integers.</summary>
    /// <remarks>
    /// Integers: random bits give every value the same chance when the number of values is a power of two; otherwise some
    /// values have one code more than others, which more bits make negligible. Fewer bits than needed leave values
    /// unreachable (GA054).
    /// </remarks>
    public int Bits { get; set; }
    /// <summary>Use Gray coding, so neighbouring values differ by a single bit. Default true.</summary>
    public bool Gray { get; set; } = true;

    /// <summary>
    /// Scales the mutation rate of this gene: its effective per-scalar (per-bit) rate is
    /// <c>min(1, MutationRate * MutationRateFactor)</c>. Default 1. 0 means the gene is never mutated
    /// (crossover still applies); values above 1 mutate it more often. Must be finite and not negative (GA042).
    /// </summary>
    /// <remarks>
    /// Custom mutation operators receive the effective rate. The generated <c>GeneCount</c>, the recommended
    /// options and the default mutation rate 1 / U still count this gene as unscaled.
    /// </remarks>
    public double MutationRateFactor { get; set; } = 1;
}
