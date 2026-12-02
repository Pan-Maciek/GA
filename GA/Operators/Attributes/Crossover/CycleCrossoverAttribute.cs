namespace GA;

/// <summary>
/// Cycle crossover (CX) for permutation genes: the positions split into cycles of the mapping A to B; the cycles are
/// taken alternately from A and B, starting with a random parent. Every value keeps a position it has in a parent. O(n).
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class CycleCrossoverAttribute : Attribute;
