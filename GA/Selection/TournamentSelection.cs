namespace GA;

/// <summary>See <see cref="Selection.Tournament"/>.</summary>
internal sealed record TournamentSelection : Selection
{
    public TournamentSelection(double size, bool replacement)
    {
        if (!(size >= 1 && size <= int.MaxValue)) // also rejects NaN
            throw new ArgumentOutOfRangeException(nameof(size), size, "Must be at least 1.");
        Size = size;
        Replacement = replacement;
    }

    public double Size { get; }
    public bool Replacement { get; }

    public override Selector CreateSelector(in SelectionSetup setup)
        => Replacement ? new RandomDraw(Size, setup.HasConstraints) : new Dealt(Size, in setup);

    /// <summary>Winner of a tournament among random individuals other than <paramref name="excluded"/> (-1: none).</summary>
    private static int Compete(in SelectionContext population, bool constrained, int size, ulong extraChance, int excluded, ref Rng rng)
    {
        Rng r = rng;
        var scores = population.Scores;
        if (extraChance > 0 && r.Chance(extraChance)) size++;
        // Drawing from one fewer and stepping over the excluded index keeps the draw uniform without retries.
        int n = scores.Length, skipFrom = n;
        if (excluded >= 0)
        {
            if (n == 1)
            {
                rng = r;
                return excluded;
            }
            n--;
            skipFrom = excluded;
        }
        int best = r.NextInt(n);
        if (best >= skipFrom) best++;
        if (!constrained)
        {
            // Every violation is 0: skip that array, random reads into it would double the cache footprint.
            double bestScore = scores[best];
            for (int k = 1; k < size; k++)
            {
                int c = r.NextInt(n);
                if (c >= skipFrom) c++;
                double s = scores[c];
                if (s > bestScore)
                {
                    best = c;
                    bestScore = s;
                }
            }
            rng = r;
            return best;
        }
        for (int k = 1; k < size; k++)
        {
            int c = r.NextInt(n);
            if (c >= skipFrom) c++;
            if (population.IsBetter(c, best)) best = c;
        }
        rng = r;
        return best;
    }

    internal sealed class RandomDraw(double size, bool constrained) : Selector
    {
        private readonly bool _constrained = constrained;
        private readonly int _size = (int)size;
        private readonly ulong _extraChance = Rng.ChanceThreshold(size - (int)size); // of one more individual

        internal bool IsFastUnconstrained => !_constrained && _extraChance == 0;
        internal int BaseSize => _size;

        public override Parents Select(in SelectionContext population, int child, ref Rng rng)
        {
            if (_constrained)
            {
                int firstC = Compete(in population, true, _size, _extraChance, -1, ref rng);
                return new Parents(firstC, Compete(in population, true, _size, _extraChance, firstC, ref rng));
            }
            ReadOnlySpan<double> scores = population.Scores;
            int n = scores.Length;
            if (n == 0) _ = scores[0]; // throws IndexOutOfRangeException
            ref double scoreRef = ref MemoryMarshal.GetReference(scores);
            Rng r = rng;
            int baseSize = _size;
            ulong extra = _extraChance;

            int s1 = baseSize;
            if (extra > 0 && r.Chance(extra)) s1++;
            int first = r.NextInt(n);
            double bestScore = Unsafe.Add(ref scoreRef, (nint)(uint)first);
            for (int k = 1; k < s1; k++)
            {
                int c = r.NextInt(n);
                double s = Unsafe.Add(ref scoreRef, (nint)(uint)c);
                if (s > bestScore)
                {
                    first = c;
                    bestScore = s;
                }
            }

            int s2 = baseSize;
            if (extra > 0 && r.Chance(extra)) s2++;
            if (n == 1)
            {
                rng = r;
                return new Parents(first, first);
            }
            int m = n - 1;
            int second = r.NextInt(m);
            second += (uint)second >= (uint)first ? 1 : 0;
            bestScore = Unsafe.Add(ref scoreRef, (nint)(uint)second);
            for (int k = 1; k < s2; k++)
            {
                int c = r.NextInt(m);
                c += (uint)c >= (uint)first ? 1 : 0;
                double s = Unsafe.Add(ref scoreRef, (nint)(uint)c);
                if (s > bestScore)
                {
                    second = c;
                    bestScore = s;
                }
            }
            rng = r;
            return new Parents(first, second);
        }
    }

    /// <summary>Tournaments take consecutive cards of shuffled decks that each hold the whole population.</summary>
    private sealed class Dealt : Selector
    {
        private readonly int _size, _seats;
        private readonly ulong _extraChance; // of the last seat taking part
        private readonly bool _constrained;
        private readonly int _population;
        private readonly int[] _cards;

        public Dealt(double size, in SelectionSetup setup)
        {
            _size = (int)size;
            _extraChance = Rng.ChanceThreshold(size - _size);
            _seats = (int)Math.Ceiling(size);
            _constrained = setup.HasConstraints;
            _population = setup.Population;
            long needed = 2L * setup.Children * _seats;
            _cards = new int[checked((int)((needed + _population - 1) / _population * _population))];
        }

        public override void Prepare(in SelectionContext population, ref Rng rng)
        {
            for (int start = 0; start < _cards.Length; start += _population)
            {
                var deck = _cards.AsSpan(start, _population);
                for (int i = 0; i < deck.Length; i++) deck[i] = i;
                SelectionMath.Shuffle(deck, ref rng);
            }
        }

        public override Parents Select(in SelectionContext population, int child, ref Rng rng)
        {
            int first = Winner(in population, 2 * child, ref rng), second = Winner(in population, 2 * child + 1, ref rng);
            // Only possible when the pair's cards come from two decks.
            if (second == first) second = Compete(in population, _constrained, _size, _extraChance, first, ref rng);
            return new Parents(first, second);
        }

        private int Winner(in SelectionContext population, int tournament, ref Rng rng)
        {
            var cards = _cards.AsSpan(tournament * _seats, _seats);
            if (_extraChance > 0 && !rng.Chance(_extraChance)) cards = cards[..^1];
            int best = cards[0];
            if (!_constrained)
            {
                var scores = population.Scores;
                double bestScore = scores[best];
                foreach (int c in cards[1..])
                {
                    double s = scores[c];
                    if (s > bestScore)
                    {
                        best = c;
                        bestScore = s;
                    }
                }
                return best;
            }
            foreach (int c in cards[1..])
                if (population.IsBetter(c, best)) best = c;
            return best;
        }
    }
}
