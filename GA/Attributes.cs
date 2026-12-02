namespace GA;

/// <summary>
/// Marks a <c>ref partial struct</c> as a genome. The source generator emits the storage
/// layout, gene accessors and the genetic operators for it.
/// </summary>
[AttributeUsage(AttributeTargets.Struct, Inherited = false)]
public sealed class GenomeAttribute : Attribute;

/// <summary>
/// A real or integer gene. Supported property shapes:
/// <list type="bullet">
/// <item><c>partial Span&lt;T&gt; Name { get; }</c> with <see cref="Length"/> set, or <c>ReadOnlySpan&lt;T&gt;</c> when your code only reads the gene</item>
/// <item><c>partial ref T Name { get; }</c></item>
/// <item><c>partial T Name { get; set; }</c></item>
/// </list>
/// <c>T</c> is <c>float</c>, <c>double</c>, an integer type from <c>sbyte</c> to <c>ulong</c>, or a struct whose fields are all of one of those types
/// (for example <c>record struct Point(float X, float Y)</c>).
/// The values each scalar may take are set with <see cref="DomainAttribute"/>.
/// <para>
/// <c>T</c> may also be an enum, declared as <c>partial TEnum Name { get; set; }</c> without a domain: the gene
/// stores the index of one of the enum's declared members in the fewest bits that fit them, and its
/// operators (random reset to another member, uniform crossover of whole values) only ever produce declared values.
/// <c>partial Span&lt;TEnum&gt; Name { get; }</c> with <see cref="Length"/> set stores the enum values themselves.
/// </para>
/// <para>
/// Flags are <c>partial bool Name { get; set; }</c>, or <c>partial BitSet Name { get; }</c> with <see cref="Length"/> set,
/// without a domain: one bit each (see <see cref="BitSet"/>).
/// </para>
/// <para>
/// <c>T</c> may also be another <see cref="GenomeAttribute"/> struct declared in the same project: <c>partial Engine Engine { get; }</c>
/// nests one genome, <c>[Gene(Length = 4)] partial GenomeSpan&lt;Wheel&gt; Wheels { get; }</c> several. The child lives inside the
/// parent's record and the parent's operators call the child's own, so it takes no <see cref="DomainAttribute"/> and no operator
/// attributes; only <see cref="MutationRateFactor"/>, which scales the rate passed to the child, applies.
/// </para>
/// <para>
/// A <c>Span&lt;T&gt;</c> gene of real or integer kind may use a sequence mutation (<see cref="InversionMutationAttribute"/>,
/// <see cref="SwapMutationAttribute"/>, <see cref="InsertionMutationAttribute"/>, <see cref="ScrambleMutationAttribute"/>)
/// instead of a per-scalar one; it then counts as one mutable unit. Permutations use <see cref="PermutationGeneAttribute"/>.
/// </para>
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class GeneAttribute : Attribute
{
    /// <summary>Number of items for <c>Span&lt;T&gt;</c> genes, and of genomes for <c>GenomeSpan&lt;T&gt;</c> genes.</summary>
    public int Length { get; set; }

    /// <summary>
    /// Scales the mutation rate of this gene: its effective per-scalar (per-bit) rate is
    /// <c>min(1, MutationRate * MutationRateFactor)</c>. Default 1. 0 means the gene is never mutated
    /// (crossover still applies); values above 1 mutate it more often. Must be finite and not negative (GA042).
    /// </summary>
    /// <remarks>
    /// Custom mutation operators receive the effective rate. The generated <c>GeneCount</c>, the recommended
    /// options and the default mutation rate 1 / U still count this gene as unscaled.
    /// </remarks>
    public double MutationRateFactor { get; set; } = 1;
}

/// <summary>
/// The domain of a <see cref="GeneAttribute"/> or <see cref="BinaryGeneAttribute"/>: every scalar of the
/// gene stays in [<see cref="Min"/>, <see cref="Max"/>] (both inclusive), e.g.
/// <c>[Gene(Length = 20), Domain(-5.12, 5.12)]</c>.
/// </summary>
/// <remarks>
/// Optional for <c>float</c> and <c>double</c> genes, which default to [-1, 1].
/// Required for integer genes: there is no sensible default range for counts, indices or choices.
/// </remarks>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Parameter, Inherited = false)]
public sealed class DomainAttribute(double min, double max) : Attribute
{
    /// <summary>Whole bounds, exact over the whole range of <c>long</c> (a <c>double</c> is exact only up to 2^53).</summary>
    public DomainAttribute(long min, long max) : this((double)min, (double)max) { }

    /// <summary>Whole bounds above <c>long.MaxValue</c>, for <c>ulong</c> genes.</summary>
    public DomainAttribute(ulong min, ulong max) : this((double)min, (double)max) { }

    /// <summary>Lower bound of every scalar in the gene. Rounded beyond 2^53; generated code uses the exact value.</summary>
    public double Min { get; } = min;
    /// <summary>Upper bound of every scalar in the gene. Rounded beyond 2^53; generated code uses the exact value.</summary>
    public double Max { get; } = max;
}

/// <summary>
/// A scalar gene stored as a fixed-point bit string. Mutated by bit flips and crossed over at
/// bit granularity. Property shape: <c>partial T Name { get; set; }</c> where T is float, double or an integer type up to 64 bits.
/// The encoded range is set with <see cref="DomainAttribute"/>.
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class BinaryGeneAttribute : Attribute
{
    /// <summary>Number of bits (1-52, or 1-64 for long and ulong). Defaults to 16 for reals and the minimum needed for integers.</summary>
    public int Bits { get; set; }
    /// <summary>Use Gray coding, so neighbouring values differ by a single bit. Default true.</summary>
    public bool Gray { get; set; } = true;

    /// <summary>
    /// Scales the mutation rate of this gene: its effective per-scalar (per-bit) rate is
    /// <c>min(1, MutationRate * MutationRateFactor)</c>. Default 1. 0 means the gene is never mutated
    /// (crossover still applies); values above 1 mutate it more often. Must be finite and not negative (GA042).
    /// </summary>
    /// <remarks>
    /// Custom mutation operators receive the effective rate. The generated <c>GeneCount</c>, the recommended
    /// options and the default mutation rate 1 / U still count this gene as unscaled.
    /// </remarks>
    public double MutationRateFactor { get; set; } = 1;
}

/// <summary>
/// A permutation gene: <c>[PermutationGene(Length = n)] public partial Span&lt;int&gt; Name { get; }</c>, always a
/// permutation of 0..n-1 (each value exactly once), stored as ints. It takes no <see cref="DomainAttribute"/>
/// and cannot be combined with <see cref="GeneAttribute"/> or <see cref="BinaryGeneAttribute"/>; the get-only
/// <c>Span&lt;int&gt;</c> shape is the only one allowed (GA044).
/// <para>
/// Initialised with a random permutation (Fisher-Yates). The crossovers are <see cref="OrderCrossoverAttribute"/>
/// (default), <see cref="PartiallyMappedCrossoverAttribute"/> and <see cref="CycleCrossoverAttribute"/>; the mutations
/// <see cref="InversionMutationAttribute"/> (default), <see cref="SwapMutationAttribute"/>,
/// <see cref="InsertionMutationAttribute"/> and <see cref="ScrambleMutationAttribute"/>. All of them keep the gene a
/// permutation, so every child is valid without repair. Do not write duplicates or out-of-range values through the span.
/// </para>
/// <para>
/// Complexity: the gene counts as <c>Length</c> decision variables (D) but as exactly one mutable unit (U): a mutation
/// is applied at most once per gene and child, with probability = mutation rate.
/// </para>
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class PermutationGeneAttribute : Attribute
{
    /// <summary>Number of items n (at least 1); the gene holds a permutation of 0..n-1.</summary>
    public int Length { get; set; }

    /// <summary>
    /// Scales the mutation rate of this gene: it is mutated with probability <c>min(1, MutationRate * MutationRateFactor)</c>.
    /// Default 1. 0 means the gene is never mutated (crossover still applies). Must be finite and not negative (GA042).
    /// </summary>
    public double MutationRateFactor { get; set; } = 1;
}

/// <summary>
/// Marks a <c>sealed partial class</c> holding problem data and one <see cref="FitnessAttribute"/>
/// method per genome type it can evaluate, e.g. <c>[Fitness] float Error(MyGenome genome)</c>.
/// The generator implements <see cref="IProblem{TGenome}"/> for each of those genome types.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class ProblemAttribute : Attribute;

/// <summary>
/// Marks a method that supplies the GA parameters. It receives the generated defaults
/// (<c>TGenome.RecommendedOptions</c>, derived from the genome's complexity) and returns the options
/// to use, typically <c>defaults with { ... }</c>. Signature: <c>GaOptions Name(GaOptions defaults)</c>
/// or <c>GaOptions Name()</c>.
/// <list type="bullet">
/// <item>On a <see cref="ProblemAttribute"/> class: an instance method. <c>[Options]</c> applies to every
/// genome the problem evaluates; <c>[Options(typeof(MyGenome))]</c> applies to one and takes precedence.</item>
/// <item>On a <see cref="GenomeAttribute"/> struct with its own <see cref="FitnessAttribute"/> method: a static
/// method used by <c>GeneticAlgorithm.Create&lt;TGenome&gt;()</c>.</item>
/// </list>
/// </summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class OptionsAttribute : Attribute
{
    public OptionsAttribute() { }
    public OptionsAttribute(Type genome) => Genome = genome;

    /// <summary>The genome these options apply to, or null for all genomes of the problem.</summary>
    public Type? Genome { get; }
}

public enum Goal
{
    Maximize,
    Minimize,
}

/// <summary>
/// Marks a fitness method: an instance method returning <c>float</c> or <c>double</c>.
/// <list type="bullet">
/// <item>On a <see cref="ProblemAttribute"/> class it takes the genome, optionally followed by workspaces (see <see cref="WorkspaceAttribute"/>).</item>
/// <item>On a <see cref="GenomeAttribute"/> struct it takes no parameters (shortcut for data-free problems).</item>
/// </list>
/// Or marks the fitness in the struct returned by an <see cref="EvaluateAttribute"/> method.
/// </summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Parameter, Inherited = false)]
public sealed class FitnessAttribute(Goal goal = Goal.Maximize) : Attribute
{
    public Goal Goal { get; } = goal;
}

/// <summary>
/// Marks a method of a <see cref="ProblemAttribute"/> class that computes fitness and constraints in one go, instead of
/// separate <see cref="FitnessAttribute"/> and <see cref="ConstraintAttribute"/> methods. It takes the genome (optionally
/// followed by workspaces, see <see cref="WorkspaceAttribute"/>) and returns a struct, e.g.
/// <code>
/// public readonly record struct Walk([Fitness(Goal.Maximize)] double Distance, [Constraint] double Sliding);
/// [Evaluate] public Walk Evaluate(Creature g) { ... }
/// </code>
/// </summary>
/// <remarks>
/// The struct has exactly one <c>[Fitness]</c> and any number of <c>[Constraint]</c> fields, properties or record
/// parameters of type <c>float</c>, <c>double</c> or <c>int</c>. Each constraint follows the rules of
/// <see cref="ConstraintAttribute"/> on its own: &lt;= 0 is satisfied. Other members are ignored. Separate
/// <c>[Constraint]</c> methods for the same genome still count. Runs in parallel.
/// </remarks>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class EvaluateAttribute : Attribute;

/// <summary>
/// On a parameterless method of a <see cref="ProblemAttribute"/> class: creates a reusable object for evaluations, such as a
/// buffer or a simulation. <see cref="FitnessAttribute"/>, <see cref="EvaluateAttribute"/>, <see cref="ConstraintAttribute"/>
/// and <see cref="RepairAttribute"/> methods receive it as an extra parameter of exactly the returned type:
/// <code>
/// [Workspace] private float[] CreateCanvas() => new float[_width * _height];
/// [Fitness] public double Similarity(Painting g, float[] canvas) { ... }
/// </code>
/// When several methods return the same type, the parameter names one: <c>[Workspace(nameof(CreateCanvas))] float[] canvas</c>.
/// </summary>
/// <remarks>
/// The method is called once per thread and problem instance, when first needed; the result must be a class, array or other
/// reference type. The object belongs to the thread during the call and keeps its content from the previous individual, so
/// reset what you read. Don't rely on that content: results would depend on the threads. Workspaces are not disposed.
/// </remarks>
/// <param name="name">On a method: its name for parameters, if not the method name. On a parameter: the wanted workspace.</param>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Parameter, Inherited = false)]
public sealed class WorkspaceAttribute(string? name = null) : Attribute
{
    public string? Name { get; } = name;
}

/// <summary>
/// Marks a constraint of a <see cref="ProblemAttribute"/> class: an instance method taking the genome and
/// returning <c>float</c> or <c>double</c>, by how much the genome <em>violates</em> it, e.g.
/// <c>[Constraint] float Weight(Pack g) =&gt; TotalWeight(g) - Capacity;</c>.
/// </summary>
/// <remarks>
/// A value &lt;= 0 means satisfied; a positive value is the amount of violation, so the engine can tell
/// "slightly" from "badly" infeasible. NaN counts as infinitely violated. A problem may declare several
/// constraints per genome; their violations are summed, so give them comparable scales.
/// <para>
/// Selection follows Deb's feasibility rules: a feasible genome beats an infeasible one, two infeasible
/// genomes are ranked by total violation, and two feasible genomes by fitness. No penalty weight is needed.
/// </para>
/// <para>It also marks the violations in the struct returned by an <see cref="EvaluateAttribute"/> method.</para>
/// </remarks>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Parameter, Inherited = false)]
public sealed class ConstraintAttribute : Attribute;

/// <summary>
/// Marks a repair method of a <see cref="ProblemAttribute"/> class, run on every new genome (initial and bred)
/// before it is evaluated: <c>void Name(MyGenome genome)</c> or <c>void Name(MyGenome genome, ref Rng rng)</c>.
/// It changes the genes in place (the repaired genome is what is inherited), e.g. to drop items until a
/// pack fits. At most one per genome. Runs in parallel, so it must only touch the genome it is given.
/// </summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class RepairAttribute : Attribute;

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

// ---------------------------------------------------------------------------------------------
// Mutation operators
// ---------------------------------------------------------------------------------------------

/// <summary>Adds N(0, sigma * (max - min)) noise and clamps to the domain. Default for real genes.</summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Parameter, Inherited = false)]
public sealed class GaussianMutationAttribute(double sigma = 0.1) : Attribute
{
    public double Sigma { get; } = sigma;
}

/// <summary>Replaces the value with a uniform random one from the domain. Default for integer genes.</summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Parameter, Inherited = false)]
public sealed class RandomResetMutationAttribute : Attribute;

/// <summary>Adds a random non-zero integer step in [-step, step]. Integer genes only.</summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Parameter, Inherited = false)]
public sealed class CreepMutationAttribute(int step = 1) : Attribute
{
    public int Step { get; } = step;
}

/// <summary>
/// Reverses the items between two distinct random positions. Default for permutation genes; also allowed on
/// <c>[Gene(Length = n)] Span&lt;T&gt;</c> genes of real and integer kind (items move whole). Applied at most once per
/// gene and child, with probability = mutation rate (the gene counts as one mutable unit).
/// </summary>
/// <remarks>
/// On ordinary genes the sequence mutations only rearrange existing values: new values come from crossover and
/// initialisation. Not applicable to <c>ref</c>/value genes, binary genes and enum genes (GA012).
/// </remarks>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class InversionMutationAttribute : Attribute;

/// <summary>
/// Exchanges the items at two distinct random positions. Allowed on permutation genes and on
/// <c>[Gene(Length = n)] Span&lt;T&gt;</c> genes of real and integer kind; see <see cref="InversionMutationAttribute"/>.
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class SwapMutationAttribute : Attribute;

/// <summary>
/// Removes the item at a random position and inserts it at another, shifting the items between. Allowed on permutation
/// genes and on <c>[Gene(Length = n)] Span&lt;T&gt;</c> genes of real and integer kind; see <see cref="InversionMutationAttribute"/>.
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class InsertionMutationAttribute : Attribute;

/// <summary>
/// Shuffles the items between two distinct random positions (the shuffle may leave them unchanged by chance).
/// Allowed on permutation genes and on <c>[Gene(Length = n)] Span&lt;T&gt;</c> genes of real and integer kind;
/// see <see cref="InversionMutationAttribute"/>.
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class ScrambleMutationAttribute : Attribute;

/// <summary>Uses a custom <see cref="IMutation{T}"/> implementation.</summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Parameter, Inherited = false)]
public sealed class MutationAttribute<TOperator> : Attribute;

// ---------------------------------------------------------------------------------------------
// Crossover operators
// ---------------------------------------------------------------------------------------------

/// <summary>
/// Each item (or bit) is taken from a random parent. Default for integer and binary genes.
/// A struct item such as <c>Point(X, Y)</c> is moved whole, unless <see cref="PerScalar"/> is set.
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Parameter, Inherited = false)]
public sealed class UniformCrossoverAttribute : Attribute
{
    /// <summary>
    /// Work on single scalars instead of whole items. Only matters for genes whose item is a struct of several
    /// scalars (e.g. <c>Span&lt;Point&gt;</c>); it has no effect on scalar items and binary genes. Default false.
    /// </summary>
    public bool PerScalar { get; set; }
}

/// <summary>
/// Prefix from parent A, suffix from parent B, cut at a random point within the gene. The cut falls between
/// items, never inside a struct item, unless <see cref="PerScalar"/> is set.
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Parameter, Inherited = false)]
public sealed class SinglePointCrossoverAttribute : Attribute
{
    /// <summary>
    /// Work on single scalars instead of whole items. Only matters for genes whose item is a struct of several
    /// scalars (e.g. <c>Span&lt;Point&gt;</c>); it has no effect on scalar items and binary genes. Default false.
    /// </summary>
    public bool PerScalar { get; set; }
}

/// <summary>
/// Middle section from parent B, the rest from parent A. Cuts fall between items, never inside a struct item,
/// unless <see cref="PerScalar"/> is set.
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Parameter, Inherited = false)]
public sealed class TwoPointCrossoverAttribute : Attribute
{
    /// <summary>
    /// Work on single scalars instead of whole items. Only matters for genes whose item is a struct of several
    /// scalars (e.g. <c>Span&lt;Point&gt;</c>); it has no effect on scalar items and binary genes. Default false.
    /// </summary>
    public bool PerScalar { get; set; }
}

/// <summary>child = t*a + (1-t)*b with a random t per gene. Real and integer genes.</summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Parameter, Inherited = false)]
public sealed class ArithmeticCrossoverAttribute : Attribute;

/// <summary>BLX-alpha: uniform sample from the parents' interval extended by alpha. Default for real genes.</summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Parameter, Inherited = false)]
public sealed class BlendCrossoverAttribute(double alpha = 0.5) : Attribute
{
    public double Alpha { get; } = alpha;
}

/// <summary>Simulated binary crossover with distribution index eta. Real genes only.</summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Parameter, Inherited = false)]
public sealed class SbxCrossoverAttribute(double eta = 15) : Attribute
{
    public double Eta { get; } = eta;
}

/// <summary>
/// Order crossover (OX1) for permutation genes, and their default: a random section of parent A stays in place and the
/// remaining values follow in the order of parent B, starting after the section. O(n).
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class OrderCrossoverAttribute : Attribute;

/// <summary>
/// Partially mapped crossover (PMX) for permutation genes: a random section of parent A stays in place, every other
/// position takes parent B's value, mapped through the section's value pairs when it would repeat one. O(n).
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class PartiallyMappedCrossoverAttribute : Attribute;

/// <summary>
/// Cycle crossover (CX) for permutation genes: the positions split into cycles of the mapping A to B; the cycles are
/// taken alternately from A and B, starting with a random parent. Every value keeps a position it has in a parent. O(n).
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class CycleCrossoverAttribute : Attribute;

/// <summary>Uses a custom <see cref="ICrossover{T}"/> implementation.</summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Parameter, Inherited = false)]
public sealed class CrossoverAttribute<TOperator> : Attribute;
