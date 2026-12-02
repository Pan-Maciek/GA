namespace GA;

/// <summary>
/// The <see cref="RouletteWheelSelection"/> wheel read with equally spaced pointers, so the number of children each
/// individual is first parent of is its expected value rounded up or down. Crossover partners are sampled
/// the same way and paired at random.
/// </summary>
public sealed record StochasticUniversalSamplingSelection : ISelection
{
    public IParentSelector CreateSelector(int populationSize, int eliteCount) => new Selector(populationSize, populationSize - eliteCount);

    private sealed class Selector(int populationSize, int children) : IParentSelector
    {
        private readonly double[] _wheel = new double[populationSize];
        private readonly int[] _first = new int[children];
        private readonly int[] _second = new int[children];

        public void Prepare(in SelectionContext population, ref Rng rng)
        {
            SelectionMath.BuildWheel(population.Scores, population.Violations, _wheel);
            SelectionMath.SampleUniversal(_wheel, _first, ref rng);
            SelectionMath.SampleUniversal(_wheel, _second, ref rng);
            // Both samples are sorted: without this, parents would mostly mate with themselves.
            SelectionMath.Shuffle(_second, ref rng);
        }

        public int Select(in SelectionContext population, int child, int parent, ref Rng rng)
            => (parent == 0 ? _first : _second)[child];
    }
}
