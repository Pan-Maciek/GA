namespace GA;

/// <summary>
/// Fitness-proportionate: each parent is an independent spin of a wheel whose slices grow linearly from the
/// worst individual (0) to the best. Works for negative scores and both goals, but is sensitive to outliers.
/// </summary>
public sealed record RouletteWheelSelection : ISelection
{
    public IParentSelector CreateSelector(int populationSize, int eliteCount) => new Selector(populationSize);

    private sealed class Selector(int populationSize) : IParentSelector
    {
        private readonly double[] _wheel = new double[populationSize];

        public void Prepare(in SelectionContext population, ref Rng rng)
            => SelectionMath.BuildWheel(population.Scores, population.Violations, _wheel);

        public int Select(in SelectionContext population, int child, int parent, ref Rng rng)
            => SelectionMath.Spin(_wheel, ref rng);
    }
}
