namespace GA;

/// <summary>
/// Marks a problem-aware crossover method on a <see cref="ProblemAttribute"/> class, replacing the genome's generated
/// crossover when breeding children from two parents.
/// </summary>
/// <remarks>
/// Supported signatures: <c>void Name(TGenome a, TGenome b, TGenome child)</c> or
/// <c>void Name(TGenome a, TGenome b, TGenome child, ref Rng rng)</c>, optionally followed by
/// <see cref="WorkspaceAttribute"/> parameters. At most one per genome. Runs in parallel across threads.
/// </remarks>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class CrossoverAttribute : Attribute;
