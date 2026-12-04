namespace GA;

/// <summary>
/// Changes the length of a variable-length gene (<c>[Gene(MaxLength = n)]</c>): applied once per child after the items are
/// mutated. Variable-length genes get it by default with <c>Insert = 0.05, Delete = 0.05</c>.
/// </summary>
/// <remarks>
/// <para>
/// With probability <c>Insert × MutationRateFactor</c> (and while the gene is shorter than its <c>MaxLength</c>), one new random
/// item is inserted at a uniformly random position, shifting the later items right. The item is uniform in the domain, or
/// comes from the item struct's <c>[Random]</c> method. Then, with probability <c>Delete × MutationRateFactor</c> (and while the
/// gene is longer than its <c>MinLength</c>), the item at a uniformly random position is removed.
/// </para>
/// <para>
/// These are fixed probabilities per child, not scaled by the mutation rate, so a decaying <c>MutationRate</c> doesn't freeze the
/// length. <c>[LengthMutation(Insert = 0, Delete = 0)]</c> turns length mutation off. Values must lie in [0, 1] (GA059).
/// </para>
/// </remarks>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class LengthMutationAttribute : Attribute
{
    /// <summary>Probability per child of inserting one random item. Default 0.05.</summary>
    public double Insert { get; set; } = 0.05;

    /// <summary>Probability per child of deleting one item. Default 0.05.</summary>
    public double Delete { get; set; } = 0.05;
}
