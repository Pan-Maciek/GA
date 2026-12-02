namespace GA;

/// <summary>
/// Marks a <c>sealed partial class</c> holding problem data and one <see cref="FitnessAttribute"/>
/// method per genome type it can evaluate, e.g. <c>[Fitness] float Error(MyGenome genome)</c>.
/// The generator implements <see cref="IProblem{TGenome}"/> for each of those genome types.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class ProblemAttribute : Attribute;
