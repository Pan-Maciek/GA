namespace GA;

/// <summary>
/// Marks an objective in the struct returned by an <see cref="EvaluateAttribute"/> method of a
/// <see cref="ProblemAttribute"/> class, e.g.
/// <code>
/// public readonly record struct Design(
///     [Objective(Goal.Minimize)] double Weight,
///     [Objective(Goal.Maximize)] double Strength,
///     [Constraint] double Stress);
/// [Evaluate] public Design Evaluate(Truss g) { ... }
/// </code>
/// </summary>
/// <remarks>
/// A multi-objective <c>[Evaluate]</c> struct declares at least two <c>[Objective]</c> fields, properties or record
/// parameters of type <c>float</c>, <c>double</c> or <c>int</c>, and no <c>[Fitness]</c> member. The generator
/// implements <see cref="IMultiObjectiveProblem{TGenome}"/> on the problem class for use with
/// <see cref="Nsga2{TGenome}"/>.
/// </remarks>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Parameter, Inherited = false)]
public sealed class ObjectiveAttribute(Goal goal = Goal.Maximize) : Attribute
{
    public Goal Goal { get; } = goal;
}
