namespace GA;

/// <summary>See <see cref="Selection.Truncation"/> and <see cref="Selection.Best"/>.</summary>
internal sealed record TruncationSelection : Selection
{
    public TruncationSelection(double fraction)
    {
        if (!(fraction > 0 && fraction <= 1)) // also rejects NaN
            throw new ArgumentOutOfRangeException(nameof(fraction), fraction, "Must be in (0, 1].");
        Fraction = fraction;
    }

    public TruncationSelection(int count)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        Count = count;
    }

    /// <summary>Exactly one of the two is set.</summary>
    public double? Fraction { get; }
    public int? Count { get; }

    public override Selector CreateSelector(in SelectionSetup setup)
    {
        int count = Count ?? Math.Max(1, (int)Math.Round(setup.Population * Fraction!.Value));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, setup.Population);
        return new BestOnly(setup.Population, count);
    }

    internal sealed class BestOnly(int population, int count) : Selector
    {
        private readonly int[] _indices = new int[population]; // the best _count come first
        private readonly int _count = count;

        internal int[] PoolIndices => _indices;
        internal int PoolCount => _count;

        public override void Prepare(in SelectionContext population, ref Rng rng)
            => SelectionMath.PartitionBest(population.Scores, population.Violations, population.HasConstraints, _indices, _count, ref rng);

        public override Parents Select(in SelectionContext population, int child, ref Rng rng)
        {
            Rng r = rng;
            int first = r.NextInt(_count);
            if (_count == 1)
            {
                rng = r;
                return new Parents(_indices[0], _indices[0]);
            }
            int second = r.NextInt(_count - 1);
            rng = r;
            if (second >= first) second++;
            return new Parents(_indices[first], _indices[second]);
        }
    }
}
