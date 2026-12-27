namespace GA;

/// <summary>
/// Marks a problem-aware mutation method on a <see cref="ProblemAttribute"/> class, run on every newly bred child
/// before <see cref="RepairAttribute"/> and evaluation.
/// </summary>
/// <remarks>
/// Supported signatures: <c>void Name(TGenome g)</c>, <c>void Name(TGenome g, ref Rng rng)</c>,
/// <c>void Name(TGenome g, float rate)</c>, or <c>void Name(TGenome g, float rate, ref Rng rng)</c>, optionally
/// followed by <see cref="WorkspaceAttribute"/> parameters. By default it runs after the genome's generated
/// <c>Mutate</c> (useful for memetic local search such as 2-opt); set <see cref="Replace"/> to <c>true</c> to replace
/// the genome's mutation completely. At most one per genome. Runs in parallel across threads.
/// </remarks>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class MutationAttribute : Attribute
{
    /// <summary>When true, replaces the genome's generated mutation instead of running after it. Default false.</summary>
    public bool Replace { get; init; }
}
