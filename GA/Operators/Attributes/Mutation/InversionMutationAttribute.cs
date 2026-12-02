namespace GA;

/// <summary>
/// Reverses the items between two distinct random positions. Default for permutation genes; also allowed on
/// <c>[Gene(Length = n)] Span&lt;T&gt;</c> genes of real and integer kind (items move whole). Applied at most once per
/// gene and child, with probability = mutation rate (the gene counts as one mutable unit).
/// </summary>
/// <remarks>
/// On ordinary genes the sequence mutations only rearrange existing values: new values come from crossover and
/// initialisation. Not applicable to <c>ref</c>/value genes, binary genes and enum genes (GA012).
/// </remarks>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class InversionMutationAttribute : Attribute;
