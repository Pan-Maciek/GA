namespace GA;

/// <summary>The built-in rates, e.g. <c>o with { MutationRate = Rate.Fixed(0.02f) }</c>.</summary>
public static class Rate
{
    /// <inheritdoc cref="FixedRate"/>
    public static FixedRate Fixed(float value) => new(value);

    /// <inheritdoc cref="DecayRate"/>
    /// <param name="from">Rate of the first generation.</param>
    /// <param name="to">Rate after <paramref name="generations"/> generations.</param>
    /// <param name="generations">How long the change takes; <see cref="GaOptions.MaxGenerations"/> when null.</param>
    public static DecayRate Decay(float from, float to, int? generations = null) => new(from, to, generations);

    /// <inheritdoc cref="StagnationRate"/>
    public static StagnationRate Stagnation(float normal, float stuck, int after) => new(normal, stuck, after);

    internal static float CheckProbability(float value, string paramName) => value >= 0f && value <= 1f // false for NaN
        ? value
        : throw new ArgumentOutOfRangeException(paramName, value, "Must be a probability in [0, 1].");
}
