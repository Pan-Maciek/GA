namespace GA;

/// <summary>Best of <see cref="Size"/> individuals drawn uniformly with replacement.</summary>
public sealed record TournamentSelection : ISelectionFactory
{
    public TournamentSelection(int size = 3)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(size, 1);
        Size = size;
    }

    /// <summary>Individuals per tournament.</summary>
    public int Size { get; }

    public ISelection CreateSelector(int populationSize, int eliteCount) => new Selector(Size);

    private sealed class Selector(int size) : ISelection
    {
        private readonly int _size = size;

        public int Select(in SelectionContext population, int child, int parent, ref Rng rng)
        {
            var scores = population.Scores;
            int best = rng.NextInt(scores.Length);
            if (!population.HasConstraints)
            {
                // Every violation is 0: skip that array, random reads into it would double the cache footprint.
                for (int k = 1; k < _size; k++)
                {
                    int c = rng.NextInt(scores.Length);
                    if (scores[c] > scores[best]) best = c;
                }
                return best;
            }
            for (int k = 1; k < _size; k++)
            {
                int c = rng.NextInt(scores.Length);
                if (population.IsBetter(c, best)) best = c;
            }
            return best;
        }
    }
}
