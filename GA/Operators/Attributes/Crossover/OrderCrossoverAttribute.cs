namespace GA;

/// <summary>
/// Order crossover (OX1) for permutation genes, and their default: a random section of parent A stays in place and the
/// remaining values follow in the order of parent B, starting after the section. O(n).
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class OrderCrossoverAttribute : Attribute;
