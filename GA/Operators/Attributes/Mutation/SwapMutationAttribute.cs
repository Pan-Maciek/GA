namespace GA;

/// <summary>
/// Exchanges the items at two distinct random positions. Allowed on permutation genes and on
/// <c>[Gene(Length = n)] Span&lt;T&gt;</c> genes of real and integer kind; see <see cref="InversionMutationAttribute"/>.
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class SwapMutationAttribute : Attribute;
