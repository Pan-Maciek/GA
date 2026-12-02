namespace GA;

/// <summary>Replaces the value with a uniform random one from the domain. Default for integer genes.</summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Parameter, Inherited = false)]
public sealed class RandomResetMutationAttribute : Attribute;
