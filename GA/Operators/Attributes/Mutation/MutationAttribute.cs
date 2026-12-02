namespace GA;

/// <summary>Uses a custom <see cref="IMutation{T}"/> implementation.</summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Parameter, Inherited = false)]
public sealed class MutationAttribute<TOperator> : Attribute;
