namespace GA;

/// <summary>Parents in proportion to the weights of an <see cref="IWeighting"/>: the base of rank, proportional and sigma-scaled selection.</summary>
internal sealed record WeightedSelection : Selection
{
    public WeightedSelection(IWeighting weighting, Sampling sampling)
    {
        ArgumentNullException.ThrowIfNull(weighting);
        if (sampling is not (Sampling.Universal or Sampling.Independent))
            throw new ArgumentOutOfRangeException(nameof(sampling), sampling, "Unknown sampling.");
        Weighting = weighting;
        Sampling = sampling;
    }

    public IWeighting Weighting { get; }
    public Sampling Sampling { get; }

    public override Selector CreateSelector(in SelectionSetup setup)
        => Sampling == Sampling.Universal ? new Universal(Weighting, setup.Population, setup.Children) : new Independent(Weighting, setup.Population);

    private sealed class Independent(IWeighting weighting, int population) : Selector
    {
        private readonly double[] _wheel = new double[population];

        public override void Prepare(in SelectionContext population, ref Rng rng) => SelectionMath.BuildWheel(weighting, in population, _wheel);

        public override Parents Select(in SelectionContext population, int child, ref Rng rng)
        {
            int first = SelectionMath.Spin(_wheel, ref rng);
            return new Parents(first, SelectionMath.SpinExcept(_wheel, first, ref rng));
        }
    }

    internal sealed class Universal(IWeighting weighting, int population, int children) : Selector
    {
        private readonly double[] _wheel = new double[population];
        private readonly int[] _first = new int[children];
        private readonly int[] _second = new int[children];

        internal int[] FirstParents => _first;
        internal int[] SecondParents => _second;

        public override void Prepare(in SelectionContext population, ref Rng rng)
        {
            SelectionMath.BuildWheel(weighting, in population, _wheel);
            SelectionMath.SampleUniversal(_wheel, _first, ref rng);
            SelectionMath.SampleUniversal(_wheel, _second, ref rng);
            // Both samples are sorted: without this, parents would mostly mate with themselves.
            SelectionMath.Shuffle(_second, ref rng);
            SelectionMath.SeparatePairs(_first, _second, ref rng);
        }

        public override Parents Select(in SelectionContext population, int child, ref Rng rng) => new(_first[child], _second[child]);
    }
}
