namespace GA;

// ---------------------------------------------------------------------------------------------
// Crossover operators
// ---------------------------------------------------------------------------------------------

/// <summary>
/// Each item (or bit) is taken from a random parent. Default for integer and binary genes.
/// A struct item such as <c>Point(X, Y)</c> is moved whole, unless <see cref="PerScalar"/> is set.
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Parameter, Inherited = false)]
public sealed class UniformCrossoverAttribute : Attribute
{
    /// <summary>
    /// Work on single scalars instead of whole items. Only matters for genes whose item is a struct of several
    /// scalars (e.g. <c>Span&lt;Point&gt;</c>); it has no effect on scalar items and binary genes. Default false.
    /// </summary>
    public bool PerScalar { get; set; }
}
