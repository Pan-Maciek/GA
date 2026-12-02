namespace GA;

/// <summary>Simulated binary crossover with distribution index eta. Real genes only.</summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Parameter, Inherited = false)]
public sealed class SbxCrossoverAttribute(double eta = 15) : Attribute
{
    public double Eta { get; } = eta;
}
