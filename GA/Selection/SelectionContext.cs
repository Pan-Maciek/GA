
namespace GA;

/// <summary>What a selection method sees of the current generation.</summary>
public readonly ref struct SelectionContext
{
    internal SelectionContext(ReadOnlySpan<double> scores, ReadOnlySpan<double> violations, ReadOnlySpan<int> elite, bool hasConstraints, int generation)
    {
        Scores = scores;
        Violations = violations;
        Elite = elite;
        HasConstraints = hasConstraints;
        Generation = generation;
    }

    /// <summary>Canonical scores: higher is better, also for minimisation problems.</summary>
    public ReadOnlySpan<double> Scores { get; }

    /// <summary>Total constraint violations; 0 = feasible.</summary>
    public ReadOnlySpan<double> Violations { get; }

    /// <summary>Indices of the <see cref="GaOptions.EliteCount"/> best individuals, best first.</summary>
    public ReadOnlySpan<int> Elite { get; }

    /// <summary>When false every violation is 0 and comparing <see cref="Scores"/> is enough.</summary>
    public bool HasConstraints { get; }

    /// <summary>Generations completed so far: 0 while the first children are bred. For methods that change over time.</summary>
    public int Generation { get; }

    /// <summary>Whether individual <paramref name="a"/> beats <paramref name="b"/>: lower violation first, then higher score.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsBetter(int a, int b) => SelectionMath.Better(Scores, Violations, a, b);
}
