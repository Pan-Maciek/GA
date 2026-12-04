namespace GA;

/// <summary>
/// A real or integer gene. Supported property shapes:
/// <list type="bullet">
/// <item><c>partial Span&lt;T&gt; Name { get; }</c> with <see cref="Length"/> set, or <c>ReadOnlySpan&lt;T&gt;</c> when your code only reads the gene</item>
/// <item><c>partial ref T Name { get; }</c></item>
/// <item><c>partial T Name { get; set; }</c></item>
/// </list>
/// <c>T</c> is <c>float</c>, <c>double</c>, an integer type from <c>sbyte</c> to <c>ulong</c>, or a struct whose fields are all of one of those types
/// (for example <c>record struct Point(float X, float Y)</c>).
/// The values each scalar may take are set with <see cref="DomainAttribute"/>.
/// <para>
/// <c>T</c> may also be an enum, declared as <c>partial TEnum Name { get; set; }</c> without a domain: the gene
/// stores the index of one of the enum's declared members in the fewest bits that fit them, and its
/// operators (random reset to another member, uniform crossover of whole values) only ever produce declared values.
/// <c>partial Span&lt;TEnum&gt; Name { get; }</c> with <see cref="Length"/> set stores the enum values themselves.
/// </para>
/// <para>
/// Flags are <c>partial bool Name { get; set; }</c>, or <c>partial BitSet Name { get; }</c> with <see cref="Length"/> set,
/// without a domain: one bit each (see <see cref="BitSet"/>).
/// </para>
/// <para>
/// <c>T</c> may also be another <see cref="GenomeAttribute"/> struct declared in the same project: <c>partial Engine Engine { get; }</c>
/// nests one genome, <c>[Gene(Length = 4)] partial GenomeSpan&lt;Wheel&gt; Wheels { get; }</c> several. The child lives inside the
/// parent's record and the parent's operators call the child's own, so it takes no <see cref="DomainAttribute"/> and no operator
/// attributes; only <see cref="MutationRateFactor"/>, which scales the rate passed to the child, applies.
/// </para>
/// <para>
/// A <c>Span&lt;T&gt;</c> gene of real or integer kind may use a sequence mutation (<see cref="InversionMutationAttribute"/>,
/// <see cref="SwapMutationAttribute"/>, <see cref="InsertionMutationAttribute"/>, <see cref="ScrambleMutationAttribute"/>,
/// <see cref="DisplacementMutationAttribute"/>, <see cref="OrOptMutationAttribute"/>)
/// instead of a per-scalar one; it then counts as one mutable unit. For permutations add <see cref="PermutationAttribute"/>.
/// </para>
/// <para>
/// A <c>Span&lt;T&gt;</c> gene with <see cref="MaxLength"/> instead of <see cref="Length"/> has a length that changes during
/// evolution, between <see cref="MinLength"/> and <see cref="MaxLength"/>: <c>Name.Length</c> is the current length, and the
/// generated <c>SetNameLength(int)</c> and <c>NameMaxLength</c> change and bound it. See <see cref="MaxLength"/>.
/// </para>
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class GeneAttribute : Attribute
{
    /// <summary>Number of items for <c>Span&lt;T&gt;</c> genes, and of genomes for <c>GenomeSpan&lt;T&gt;</c> genes.</summary>
    public int Length { get; set; }

    /// <summary>
    /// Makes a <c>Span&lt;T&gt;</c> gene variable-length: it holds between <see cref="MinLength"/> and <c>MaxLength</c> items,
    /// and its <c>Length</c> is the current length. Cannot be combined with <see cref="Length"/> (GA059).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Allowed for spans of real, integer, struct and enum items. Not for permutation, binary, <c>BitSet</c>,
    /// <c>GenomeSpan&lt;T&gt;</c> and single-value genes (GA059), nor with custom or permutation operators (GA060).
    /// </para>
    /// <para>
    /// The record keeps room for <c>MaxLength</c> items, and the items past the current length are always zero, so copies,
    /// duplicate detection and checkpoints work as for fixed genes. The genome gets <c>SetNameLength(int)</c>, which throws
    /// outside [MinLength, MaxLength], and the constant <c>NameMaxLength</c>.
    /// </para>
    /// <para>
    /// Initial genes get a uniform length in [MinLength, MaxLength]. The default crossover is cut-and-splice: a prefix of one
    /// parent followed by a suffix of the other, with a length that stays in range. Mutation changes the live items as on a
    /// fixed gene, and <see cref="LengthMutationAttribute"/> inserts and deletes items.
    /// </para>
    /// </remarks>
    public int MaxLength { get; set; }

    /// <summary>The fewest items a variable-length gene (one with <see cref="MaxLength"/>) may hold. Default 0.</summary>
    public int MinLength { get; set; }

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
