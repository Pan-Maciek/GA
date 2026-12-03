namespace GA;

/// <summary>
/// Alternating-position crossover (AP) for permutation genes: reads the parents' values in turn (A's first, B's first, A's
/// second, ...), starting with a random parent, and appends each one that is not in the child yet. O(n).
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class AlternatingPositionCrossoverAttribute : Attribute;
