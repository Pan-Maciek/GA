namespace GA;

/// <summary>
/// Partially mapped crossover (PMX) for permutation genes: a random section of parent A stays in place, every other
/// position takes parent B's value, mapped through the section's value pairs when it would repeat one. O(n).
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class PartiallyMappedCrossoverAttribute : Attribute;
