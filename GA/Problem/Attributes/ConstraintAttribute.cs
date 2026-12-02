namespace GA;

/// <summary>
/// Marks a constraint of a <see cref="ProblemAttribute"/> class: an instance method taking the genome and
/// returning <c>float</c> or <c>double</c>, by how much the genome <em>violates</em> it, e.g.
/// <c>[Constraint] float Weight(Pack g) =&gt; TotalWeight(g) - Capacity;</c>.
/// </summary>
/// <remarks>
/// A value &lt;= 0 means satisfied; a positive value is the amount of violation, so the engine can tell
/// "slightly" from "badly" infeasible. NaN counts as infinitely violated. A problem may declare several
/// constraints per genome; their violations are summed, so give them comparable scales.
/// <para>
/// Selection follows Deb's feasibility rules: a feasible genome beats an infeasible one, two infeasible
/// genomes are ranked by total violation, and two feasible genomes by fitness. No penalty weight is needed.
/// </para>
/// <para>It also marks the violations in the struct returned by an <see cref="EvaluateAttribute"/> method.</para>
/// </remarks>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Parameter, Inherited = false)]
public sealed class ConstraintAttribute : Attribute;
