namespace GA;

/// <summary>What a selection method sees of the current generation. What never changes is in <see cref="SelectionSetup"/>.</summary>
public readonly ref struct SelectionContext
{
    private readonly PopulationRanking _ranking;
    private readonly bool _constrained;

    internal SelectionContext(ReadOnlySpan<double> scores, ReadOnlySpan<double> violations, bool constrained, PopulationRanking ranking, int generation)
    {
        Scores = scores;
        Violations = violations;
        _constrained = constrained;
        _ranking = ranking;
        Generation = generation;
    }

    internal bool HasConstraints => _constrained;

    /// <summary>Number of individuals.</summary>
    public int Count => Scores.Length;

    /// <summary>Canonical scores: higher is better, also for minimisation problems.</summary>
    public ReadOnlySpan<double> Scores { get; }

    /// <summary>Total constraint violations; 0 = feasible.</summary>
    public ReadOnlySpan<double> Violations { get; }

    /// <summary>
    /// Indices of all individuals from the worst to the best, by the feasibility rules; ties are in no particular order. Sorted on first use in
    /// a generation, so it costs nothing when unused. Read it in <see cref="Selector.Prepare"/>, not first in
    /// <see cref="Selector.Select"/>, where the other threads would wait for the sort.
    /// </summary>
    public ReadOnlySpan<int> WorstToBest => _ranking.Get(Scores, Violations);

    /// <summary>Generations completed so far: 0 while the first children are bred. For methods that change over time.</summary>
    public int Generation { get; }

    /// <summary>Whether individual <paramref name="a"/> beats <paramref name="b"/>: lower violation first, then higher score.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsBetter(int a, int b) => _constrained ? SelectionMath.Better(Scores, Violations, a, b) : Scores[a] > Scores[b];
}
