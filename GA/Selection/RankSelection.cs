namespace GA;

/// <summary>
/// Linear ranking: each parent is an independent spin of a wheel whose weights depend only on an individual's rank,
/// going linearly from <c>2 - Pressure</c> for the worst to <see cref="Pressure"/> for the best (the average weight is 1).
/// Ranks follow the feasibility rules, and individuals that tie exactly share the average weight of their positions.
/// Insensitive to the scale and outliers of the scores, unlike <see cref="RouletteWheelSelection"/>.
/// </summary>
public sealed record RankSelection : ISelection
{
    public RankSelection(float pressure = 2f)
    {
        if (!(pressure >= 1f && pressure <= 2f)) // also rejects NaN
            throw new ArgumentOutOfRangeException(nameof(pressure), pressure, "Must be in [1, 2].");
        Pressure = pressure;
    }

    /// <summary>Selective pressure in [1, 2]: the best individual weighs <c>Pressure</c>, the worst <c>2 - Pressure</c> (1 = uniform).</summary>
    public float Pressure { get; }

    public IParentSelector CreateSelector(int populationSize, int eliteCount) => new Selector(populationSize, Pressure);

    private sealed class Selector(int populationSize, double pressure) : IParentSelector
    {
        private readonly double[] _wheel = new double[populationSize];
        private readonly int[] _order = new int[populationSize];
        private readonly double _pressure = pressure;

        public void Prepare(in SelectionContext population, ref Rng rng)
            => SelectionMath.BuildRankWheel(population.Scores, population.Violations, _pressure, _order, _wheel);

        public int Select(in SelectionContext population, int child, int parent, ref Rng rng)
            => SelectionMath.Spin(_wheel, ref rng);
    }
}
