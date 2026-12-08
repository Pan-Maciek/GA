namespace GA;

/// <summary>
/// Marks the method of a <see cref="ProblemAttribute"/> class that gives the sizes of a genome whose genes are sized at run
/// time (<c>[Gene(Length = Gene.Runtime)]</c>): an instance method without parameters that returns the genome's generated
/// <c>Shape</c>, e.g. <c>[Shape] Route.Shape Shape() =&gt; new(orderLength: Stops.Length);</c>.
/// </summary>
/// <remarks>
/// The engine calls it once, when it is created; the population and every view use that shape for the whole run. A problem
/// that evaluates such a genome must have one per genome.
/// </remarks>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class ShapeAttribute : Attribute;
