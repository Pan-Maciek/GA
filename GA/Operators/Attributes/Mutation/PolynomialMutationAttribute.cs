namespace GA;

/// <summary>
/// Polynomial mutation (Deb) with distribution index eta, the usual partner of <see cref="SbxCrossoverAttribute"/>: mostly
/// small steps, sometimes one across the domain. A larger eta keeps the value closer. The step is scaled to the distance
/// from the bounds, so values do not pile up on them. Real genes only.
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Parameter, Inherited = false)]
public sealed class PolynomialMutationAttribute(double eta = 20) : Attribute
{
    public double Eta { get; } = eta;
}
