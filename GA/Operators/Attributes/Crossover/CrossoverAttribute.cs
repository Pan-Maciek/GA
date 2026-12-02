namespace GA;

/// <summary>Uses a custom <see cref="ICrossover{T}"/> implementation.</summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Parameter, Inherited = false)]
public sealed class CrossoverAttribute<TOperator> : Attribute;
