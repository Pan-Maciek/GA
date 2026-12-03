namespace GA;

/// <summary>
/// Reverses the items between two distinct random positions. Default for permutation genes; also allowed on
/// <c>[Gene(Length = n)] Span&lt;T&gt;</c> genes of real and integer kind (items move whole). Applied at most once per
/// gene and child, with probability = mutation rate (the gene counts as one mutable unit).
/// </summary>
/// <remarks>
/// A gene may have several sequence mutations (inversion, swap, insertion, displacement, Or-opt, scramble), e.g.
/// <c>InversionMutation, OrOptMutation(Weight = 2)</c>. Each time the gene is mutated, one of them is picked at random by
/// <see cref="Weight"/>, so the mutation rate keeps its meaning.
/// <para/>
/// On ordinary genes the sequence mutations only rearrange existing values: new values come from crossover and
/// initialisation. Not applicable to <c>ref</c>/value genes, binary genes and enum genes (GA012).
/// </remarks>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class InversionMutationAttribute : Attribute
{
    /// <summary>
    /// How often this mutation is picked when the gene has several sequence mutations, relative to the weights of the others.
    /// A finite value > 0, default 1. No effect on a gene with one mutation.
    /// </summary>
    public double Weight { get; set; } = 1;
}
