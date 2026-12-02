namespace GA;

/// <summary>The built-in selection methods, e.g. <c>o with { Selection = Selection.Truncation(0.3f) }</c>.</summary>
public static class Selection
{
    /// <inheritdoc cref="RouletteWheelSelection"/>
    public static RouletteWheelSelection RouletteWheel { get; } = new();

    /// <inheritdoc cref="StochasticUniversalSamplingSelection"/>
    public static StochasticUniversalSamplingSelection StochasticUniversalSampling { get; } = new();

    /// <inheritdoc cref="EliteSelection"/>
    public static EliteSelection Elite { get; } = new();

    /// <inheritdoc cref="TournamentSelection"/>
    /// <param name="size">Individuals per tournament, at least 1 (1 selects uniformly at random).</param>
    public static TournamentSelection Tournament(int size = 3) => new(size);

    /// <inheritdoc cref="RankSelection"/>
    /// <param name="pressure">Selective pressure in [1, 2]: the best individual weighs <c>pressure</c>, the worst <c>2 - pressure</c> (1 = uniform).</param>
    public static RankSelection Rank(float pressure = 2f) => new(pressure);

    /// <inheritdoc cref="TruncationSelection"/>
    /// <param name="fraction">Fraction in (0, 1] of the population that may become parents (rounded, at least one individual).</param>
    public static TruncationSelection Truncation(float fraction = 0.5f) => new(fraction);
}
