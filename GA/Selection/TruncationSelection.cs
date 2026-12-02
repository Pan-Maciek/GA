namespace GA;

/// <summary>Uniformly from the best <see cref="Fraction"/> of the population.</summary>
public sealed record TruncationSelection : ISelection
{
    public TruncationSelection(float fraction = 0.5f)
    {
        if (!(fraction > 0f && fraction <= 1f)) // also rejects NaN
            throw new ArgumentOutOfRangeException(nameof(fraction), fraction, "Must be in (0, 1].");
        Fraction = fraction;
    }

    /// <summary>Fraction in (0, 1] of the population that may become parents (rounded, at least one individual).</summary>
    public float Fraction { get; }

    public IParentSelector CreateSelector(int populationSize, int eliteCount)
        => new Selector(populationSize, Math.Max(1, (int)Math.Round((double)populationSize * Fraction)));

    private sealed class Selector(int populationSize, int count) : IParentSelector
    {
        private readonly int[] _indices = new int[populationSize]; // the best _count come first
        private readonly int _count = count;

        public void Prepare(in SelectionContext population, ref Rng rng)
            => SelectionMath.PartitionBest(population.Scores, population.Violations, _indices, _count, ref rng);

        public int Select(in SelectionContext population, int child, int parent, ref Rng rng)
            => _indices[rng.NextInt(_count)];
    }
}
