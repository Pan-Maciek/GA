namespace GA;

/// <summary>Adds a random non-zero integer step in [-step, step]. Integer genes only.</summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Parameter, Inherited = false)]
public sealed class CreepMutationAttribute(int step = 1) : Attribute
{
    public int Step { get; } = step;
}
