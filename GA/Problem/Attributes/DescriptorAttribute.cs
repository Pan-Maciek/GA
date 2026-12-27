namespace GA;

/// <summary>
/// Marks a behavioral descriptor (feature axis) in the struct returned by an <see cref="EvaluateAttribute"/> method
/// of a <see cref="ProblemAttribute"/> class, for Quality-Diversity illumination with <see cref="MapElites{TGenome}"/>.
/// </summary>
/// <remarks>
/// Combine one <c>[Fitness]</c> member with one or more <c>[Descriptor(min, max)]</c> members (and any number of
/// <c>[Constraint]</c> members) of type <c>float</c>, <c>double</c> or <c>int</c>. The generator implements both
/// <see cref="IProblem{TGenome}"/> and <see cref="IQualityDiversityProblem{TGenome}"/> on the problem class.
/// </remarks>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Parameter, Inherited = false)]
public sealed class DescriptorAttribute(double min, double max) : Attribute
{
    /// <summary>Lower bound of this descriptor axis (must be finite and less than <see cref="Max"/>).</summary>
    public double Min { get; } = min;

    /// <summary>Upper bound of this descriptor axis (must be finite and greater than <see cref="Min"/>).</summary>
    public double Max { get; } = max;

    /// <summary>Default number of grid bins along this axis (at least 1). Default 10; can be overridden via <see cref="MapElitesOptions.Bins"/>.</summary>
    public int Bins { get; init; } = 10;
}
