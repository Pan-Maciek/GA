namespace GA;

/// <summary>
/// A permutation gene: <c>[PermutationGene(Length = n)] public partial Span&lt;int&gt; Name { get; }</c>, always a
/// permutation of 0..n-1 (each value exactly once), stored as ints. It takes no <see cref="DomainAttribute"/>
/// and cannot be combined with <see cref="GeneAttribute"/> or <see cref="BinaryGeneAttribute"/>; the get-only
/// <c>Span&lt;int&gt;</c> shape is the only one allowed (GA044).
/// <para>
/// Initialised with a random permutation (Fisher-Yates). The crossovers are <see cref="OrderCrossoverAttribute"/>
/// (default), <see cref="PartiallyMappedCrossoverAttribute"/> and <see cref="CycleCrossoverAttribute"/>; the mutations
/// <see cref="InversionMutationAttribute"/> (default), <see cref="SwapMutationAttribute"/>,
/// <see cref="InsertionMutationAttribute"/> and <see cref="ScrambleMutationAttribute"/>. All of them keep the gene a
/// permutation, so every child is valid without repair. Do not write duplicates or out-of-range values through the span.
/// </para>
/// <para>
/// Complexity: the gene counts as <c>Length</c> decision variables (D) but as exactly one mutable unit (U): a mutation
/// is applied at most once per gene and child, with probability = mutation rate.
/// </para>
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class PermutationGeneAttribute : Attribute
{
    /// <summary>Number of items n (at least 1); the gene holds a permutation of 0..n-1.</summary>
    public int Length { get; set; }

    /// <summary>
    /// Scales the mutation rate of this gene: it is mutated with probability <c>min(1, MutationRate * MutationRateFactor)</c>.
    /// Default 1. 0 means the gene is never mutated (crossover still applies). Must be finite and not negative (GA042).
    /// </summary>
    public double MutationRateFactor { get; set; } = 1;
}
