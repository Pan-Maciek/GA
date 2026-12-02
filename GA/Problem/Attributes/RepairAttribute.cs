namespace GA;

/// <summary>
/// Marks a repair method of a <see cref="ProblemAttribute"/> class, run on every new genome (initial and bred)
/// before it is evaluated: <c>void Name(MyGenome genome)</c> or <c>void Name(MyGenome genome, ref Rng rng)</c>.
/// It changes the genes in place (the repaired genome is what is inherited), e.g. to drop items until a
/// pack fits. At most one per genome. Runs in parallel, so it must only touch the genome it is given.
/// </summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class RepairAttribute : Attribute;
