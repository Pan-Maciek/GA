namespace GA;

/// <summary>
/// Makes a <see cref="GeneAttribute"/> a permutation gene: <c>[Permutation, Gene(Length = n)] public partial Span&lt;int&gt; Name { get; }</c>, always a
/// permutation of 0..n-1 (each value exactly once), stored as ints. <see cref="GeneAttribute.Length"/> (at least 1) and
/// <see cref="GeneAttribute.MutationRateFactor"/> are set on the <c>[Gene]</c>. It takes no <see cref="DomainAttribute"/>
/// and cannot be combined with <see cref="BinaryAttribute"/>; the get-only <c>Span&lt;int&gt;</c> shape (or
/// <c>ReadOnlySpan&lt;int&gt;</c>) is the only one allowed (GA044).
/// <para>
/// Initialised with a random permutation (Fisher-Yates). The crossovers are <see cref="OrderCrossoverAttribute"/>
/// (default), <see cref="PartiallyMappedCrossoverAttribute"/>, <see cref="CycleCrossoverAttribute"/>,
/// <see cref="PositionBasedCrossoverAttribute"/>, <see cref="AlternatingPositionCrossoverAttribute"/> and
/// <see cref="EdgeRecombinationCrossoverAttribute"/>; the mutations
/// <see cref="InversionMutationAttribute"/> (default), <see cref="SwapMutationAttribute"/>,
/// <see cref="InsertionMutationAttribute"/>, <see cref="DisplacementMutationAttribute"/>,
/// <see cref="OrOptMutationAttribute"/> and <see cref="ScrambleMutationAttribute"/>. All of them keep the gene a
/// permutation, so every child is valid without repair. Do not write duplicates or out-of-range values through the span.
/// </para>
/// <para>
/// Complexity: the gene counts as <c>Length</c> decision variables (D) but as exactly one mutable unit (U): a mutation
/// is applied at most once per gene and child, with probability = mutation rate.
/// </para>
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class PermutationAttribute : Attribute;
