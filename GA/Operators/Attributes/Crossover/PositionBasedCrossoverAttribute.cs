namespace GA;

/// <summary>
/// Position-based crossover (POS) for permutation genes: each position keeps parent A's value with probability 1/2; the
/// remaining values fill the other positions in the order of parent B. O(n).
/// </summary>
/// <remarks>
/// This is also order-based crossover (OX2), which reorders a random set of values as in parent B and leaves the others in
/// place: with each value chosen with probability 1/2, both give the same distribution of children.
/// </remarks>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class PositionBasedCrossoverAttribute : Attribute;
