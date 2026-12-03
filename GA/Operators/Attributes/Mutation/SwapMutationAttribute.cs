namespace GA;

/// <summary>
/// Exchanges the items at two distinct random positions. Allowed on permutation genes and on
/// <c>[Gene(Length = n)] Span&lt;T&gt;</c> genes of real and integer kind; see <see cref="InversionMutationAttribute"/>.
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class SwapMutationAttribute : Attribute
{
    /// <summary>
    /// How often this mutation is picked when the gene has several sequence mutations, relative to the weights of the others.
    /// A finite value > 0, default 1. No effect on a gene with one mutation.
    /// </summary>
    public double Weight { get; set; } = 1;
}
