namespace GA;

/// <summary>
/// Middle section from parent B, the rest from parent A. Cuts fall between items, never inside a struct item,
/// unless <see cref="PerScalar"/> is set.
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Parameter, Inherited = false)]
public sealed class TwoPointCrossoverAttribute : Attribute
{
    /// <summary>
    /// Work on single scalars instead of whole items. Only matters for genes whose item is a struct of several
    /// scalars (e.g. <c>Span&lt;Point&gt;</c>); it has no effect on scalar items and binary genes. Default false.
    /// </summary>
    public bool PerScalar { get; set; }
}
