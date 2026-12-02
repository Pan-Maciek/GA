namespace GA;

/// <summary>Indices of a child's parents. Without crossover the child is a copy of <paramref name="First"/>.</summary>
/// <param name="First">The first parent.</param>
/// <param name="Second">The crossover partner. Crossing an individual with itself gives a copy, so it should differ from <paramref name="First"/>.</param>
public readonly record struct Parents(int First, int Second);
