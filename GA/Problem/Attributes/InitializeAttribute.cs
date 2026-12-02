namespace GA;

/// <summary>
/// Marks a method of a <see cref="ProblemAttribute"/> class that seeds the initial population, e.g. with known
/// solutions: <c>void Name(MyGenome genome, int index)</c>, <c>void Name(MyGenome genome, ref Rng rng)</c> or
/// <c>void Name(MyGenome genome, int index, ref Rng rng)</c>. It is called once per individual of the initial
/// population (<c>index</c> is 0 .. PopulationSize-1), after every gene was randomized and before
/// <see cref="RepairAttribute"/> and evaluation. Genes it does not write keep their random values, so it can
/// return early for indices that have no known solution. Values are not clamped to the genes' domains.
/// At most one per genome. Runs in parallel, so it must only touch the genome it is given.
/// </summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class InitializeAttribute : Attribute;
