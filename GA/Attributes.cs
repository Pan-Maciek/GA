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
/// <item><c>partial Span&lt;T&gt; Name { get; }</c> with <see cref="Length"/> set</item>
/// <item><c>partial ref T Name { get; }</c></item>
/// <item><c>partial T Name { get; set; }</c></item>
/// </list>
/// <c>T</c> is <c>float</c>, <c>double</c>, <c>int</c>, or a struct whose fields are all of one of those types
/// (for example <c>record struct Point(float X, float Y)</c>).
/// The values each scalar may take are set with <see cref="DomainAttribute"/>.
/// <para>
/// <c>T</c> may also be an enum, declared as <c>partial TEnum Name { get; set; }</c> without a domain: the gene
/// stores the index of one of the enum's declared members in the fewest bits that fit them, and its
/// operators (random reset to another member, uniform crossover of whole values) only ever produce declared values.
/// </para>
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class GeneAttribute : Attribute
{
    /// <summary>Number of items for <c>Span&lt;T&gt;</c> genes.</summary>
    public int Length { get; set; }
}

/// <summary>
/// The domain of a <see cref="GeneAttribute"/> or <see cref="BinaryGeneAttribute"/>: every scalar of the
/// gene stays in [<see cref="Min"/>, <see cref="Max"/>] (both inclusive), e.g.
/// <c>[Gene(Length = 20), Domain(-5.12, 5.12)]</c>.
/// </summary>
/// <remarks>
/// Optional for <c>float</c> and <c>double</c> genes, which default to [-1, 1].
/// Required for <c>int</c> genes: there is no sensible default range for counts, indices or choices.
/// </remarks>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class DomainAttribute(double min, double max) : Attribute
{
    /// <summary>Lower bound of every scalar in the gene.</summary>
    public double Min { get; } = min;
    /// <summary>Upper bound of every scalar in the gene.</summary>
    public double Max { get; } = max;
}

/// <summary>
/// A scalar gene stored as a fixed-point bit string. Mutated by bit flips and crossed over at
/// bit granularity. Property shape: <c>partial T Name { get; set; }</c> where T is float, double or int.
/// The encoded range is set with <see cref="DomainAttribute"/>.
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class BinaryGeneAttribute : Attribute
{
    /// <summary>Number of bits (1-52). Defaults to 16 for reals and the minimum needed for integers.</summary>
    public int Bits { get; set; }
    /// <summary>Use Gray coding, so neighbouring values differ by a single bit. Default true.</summary>
    public bool Gray { get; set; } = true;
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
/// <item>On a <see cref="ProblemAttribute"/> class it takes the genome as its only parameter.</item>
/// <item>On a <see cref="GenomeAttribute"/> struct it takes no parameters (shortcut for data-free problems).</item>
/// </list>
/// </summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class FitnessAttribute(Goal goal = Goal.Maximize) : Attribute
{
    public Goal Goal { get; } = goal;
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
/// </remarks>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class ConstraintAttribute : Attribute;

/// <summary>
/// Marks a repair method of a <see cref="ProblemAttribute"/> class, run on every new genome (initial and bred)
/// before it is evaluated: <c>void Name(MyGenome genome)</c> or <c>void Name(MyGenome genome, ref Rng rng)</c>.
/// It changes the genes in place (the repaired genome is what is inherited), e.g. to drop items until a
/// pack fits. At most one per genome. Runs in parallel, so it must only touch the genome it is given.
/// </summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class RepairAttribute : Attribute;

// ---------------------------------------------------------------------------------------------
// Mutation operators
// ---------------------------------------------------------------------------------------------

/// <summary>Adds N(0, sigma * (max - min)) noise and clamps to the domain. Default for real genes.</summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class GaussianMutationAttribute(double sigma = 0.1) : Attribute
{
    public double Sigma { get; } = sigma;
}

/// <summary>Replaces the value with a uniform random one from the domain. Default for integer genes.</summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class RandomResetMutationAttribute : Attribute;

/// <summary>Adds a random non-zero integer step in [-step, step]. Integer genes only.</summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class CreepMutationAttribute(int step = 1) : Attribute
{
    public int Step { get; } = step;
}

/// <summary>Uses a custom <see cref="IMutation{T}"/> implementation.</summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class MutationAttribute<TOperator> : Attribute;

// ---------------------------------------------------------------------------------------------
// Crossover operators
// ---------------------------------------------------------------------------------------------

/// <summary>Each scalar (or bit) is taken from a random parent. Default for integer and binary genes.</summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class UniformCrossoverAttribute : Attribute;

/// <summary>Prefix from parent A, suffix from parent B, cut at a random point within the gene.</summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class SinglePointCrossoverAttribute : Attribute;

/// <summary>Middle section from parent B, the rest from parent A.</summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class TwoPointCrossoverAttribute : Attribute;

/// <summary>child = t*a + (1-t)*b with a random t per gene. Real and integer genes.</summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class ArithmeticCrossoverAttribute : Attribute;

/// <summary>BLX-alpha: uniform sample from the parents' interval extended by alpha. Default for real genes.</summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class BlendCrossoverAttribute(double alpha = 0.5) : Attribute
{
    public double Alpha { get; } = alpha;
}

/// <summary>Simulated binary crossover with distribution index eta. Real genes only.</summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class SbxCrossoverAttribute(double eta = 15) : Attribute
{
    public double Eta { get; } = eta;
}

/// <summary>Uses a custom <see cref="ICrossover{T}"/> implementation.</summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class CrossoverAttribute<TOperator> : Attribute;
