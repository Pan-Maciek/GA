namespace GA;

// ---------------------------------------------------------------------------------------------
// Mutation operators
// ---------------------------------------------------------------------------------------------

/// <summary>Adds N(0, sigma * (max - min)) noise and clamps to the domain. Default for real genes.</summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Parameter, Inherited = false)]
public sealed class GaussianMutationAttribute(double sigma = 0.1) : Attribute
{
    public double Sigma { get; } = sigma;
}
