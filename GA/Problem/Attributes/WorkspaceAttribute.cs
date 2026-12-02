namespace GA;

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
