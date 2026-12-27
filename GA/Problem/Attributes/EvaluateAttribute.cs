namespace GA;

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
/// The struct declares either a single <c>[Fitness]</c> member (for single-objective engines via
/// <see cref="IProblem{TGenome}"/>, optionally accompanied by one or more <c>[Descriptor]</c> members for
/// Quality-Diversity illumination via <see cref="IQualityDiversityProblem{TGenome}"/> and
/// <see cref="MapElites{TGenome}"/>) or two or more <c>[Objective]</c> members (for multi-objective engines such as
/// <see cref="Nsga2{TGenome}"/> via <see cref="IMultiObjectiveProblem{TGenome}"/>), plus any number of
/// <c>[Constraint]</c> fields, properties or record parameters of type <c>float</c>, <c>double</c> or <c>int</c>.
/// Each constraint follows the rules of <see cref="ConstraintAttribute"/> on its own: &lt;= 0 is satisfied. Other
/// members are ignored. Separate <c>[Constraint]</c> methods for the same genome still count. Runs in parallel.
/// </remarks>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class EvaluateAttribute : Attribute;
