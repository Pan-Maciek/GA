namespace GA;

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
