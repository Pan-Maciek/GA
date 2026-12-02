namespace GA;

/// <summary>BLX-alpha: uniform sample from the parents' interval extended by alpha. Default for real genes.</summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Parameter, Inherited = false)]
public sealed class BlendCrossoverAttribute(double alpha = 0.5) : Attribute
{
    public double Alpha { get; } = alpha;
}
