namespace GA;

/// <summary>child = t*a + (1-t)*b with a random t per gene. Real and integer genes.</summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Parameter, Inherited = false)]
public sealed class ArithmeticCrossoverAttribute : Attribute;
