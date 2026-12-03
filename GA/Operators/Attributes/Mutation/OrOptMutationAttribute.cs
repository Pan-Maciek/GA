namespace GA;

/// <summary>
/// Moves a section of one to three items to another place, reversed half of the time (an Or-opt move for tours). Allowed on
/// permutation genes and on <c>[Gene(Length = n)] Span&lt;T&gt;</c> genes of real and integer kind; see <see cref="InversionMutationAttribute"/>.
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class OrOptMutationAttribute : Attribute
{
    /// <summary>
    /// How often this mutation is picked when the gene has several sequence mutations, relative to the weights of the others.
    /// A finite value > 0, default 1. No effect on a gene with one mutation.
    /// </summary>
    public double Weight { get; set; } = 1;
}
