namespace GA;

/// <summary>
/// Marks the method that creates random values, instead of drawing every scalar uniformly from its domain. It gets its own
/// <c>ref Rng</c>, so seeded runs stay reproducible. At most one per struct or genome, and per genome of a problem.
/// <list type="bullet">
/// <item>On a struct that is the item of a <see cref="GeneAttribute"/>: <c>[Random] public static Point Create(ref Rng rng)</c>
/// creates one item, for the initial population and for <see cref="RandomResetMutationAttribute"/>, which then replaces whole items.</item>
/// <item>On a <see cref="GenomeAttribute"/>, nested or not: <c>[Random] void Name(ref Rng rng)</c>, for the initial population.</item>
/// <item>On a <see cref="ProblemAttribute"/> class: <c>[Random] void Name(MyGenome genome, ref Rng rng)</c>, also with
/// <see cref="WorkspaceAttribute"/> objects, for the initial population. The same as on the genome, with access to the problem's
/// data; it replaces the genome's own method. Runs before <see cref="InitializeAttribute"/>.</item>
/// </list>
/// </summary>
/// <remarks>
/// On genomes and problems the method constructs the whole genome: nothing is randomized before it, so it must write every gene.
/// Call <c>Child.Randomize(child, ref rng)</c> for nested genomes, and on problems <c>MyGenome.Randomize(genome, ref rng)</c> for
/// individuals that should be random after all (never from the genome's own method: it would call itself). Values are not
/// clamped to the genes' domains, but later mutations and crossovers may clamp them. Runs in parallel.
/// </remarks>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class RandomAttribute : Attribute;
