namespace GA;

/// <summary>
/// Edge recombination crossover (ERX) for permutation genes that are closed tours: the child is built from pairs of
/// neighbours that occur in a parent, those in both parents first. Direction and starting point of a tour do not matter,
/// so it does not suit genes where the position itself has a meaning. O(n), with a larger constant than the other crossovers.
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class EdgeRecombinationCrossoverAttribute : Attribute;
