
namespace GA;

public partial class GeneticAlgorithm<TGenome>
{
    /// <summary>
    /// Replaces individual <paramref name="index"/> with a copy of <paramref name="genome"/>, which is repaired and evaluated like
    /// a new child, and updates <see cref="BestIndex"/> and, if it is better, <see cref="Best"/>. Allocates nothing.
    /// </summary>
    /// <remarks>
    /// Unlike writing through <see cref="this[int]"/>, this keeps the stored scores right. Call it between steps or in an event
    /// handler, never from two threads at once. The time counts towards <see cref="Elapsed"/>; <see cref="BestImproved"/> is not
    /// raised. When the evaluation throws, the population is unchanged.
    /// </remarks>
    /// <param name="index">In [0, <see cref="PopulationSize"/>).</param>
    /// <param name="genome">Any view, also one of this engine. Only read. Values are not clamped to the genes' domains.</param>
    public void Replace(int index, TGenome genome)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, PopulationSize);
        ReplaceAll([index], genome);
    }

    /// <summary>
    /// Replaces the <paramref name="count"/> worst individuals with copies of <paramref name="genome"/>, e.g. the best of another
    /// island or of an earlier run. The genome is repaired and evaluated once, however many copies there are. See
    /// <see cref="Replace"/> for the details.
    /// </summary>
    /// <param name="genome">Any view, also one of this engine. Only read. Values are not clamped to the genes' domains.</param>
    /// <param name="count">In [1, <see cref="PopulationSize"/>]. Nothing is allocated up to 64.</param>
    public void Inject(TGenome genome, int count = 1)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, PopulationSize);
        Span<int> worst = count <= 64 ? stackalloc int[count] : new int[count];
        SelectWorst(worst);
        ReplaceAll(worst, genome);
    }

    private void ReplaceAll(ReadOnlySpan<int> indices, TGenome genome)
    {
        long start = Stopwatch.GetTimestamp();
        // Between steps nothing in _next is needed, so the copy is prepared there: the genome may be a view of any individual.
        int scratch = indices[0];
        TGenome.Copy(genome, _next.View<TGenome>(scratch));
        _problem.Repair(_next, scratch, scratch + 1, _seed, InjectStream(Generation));
        EvaluateNext(scratch, scratch + 1);
        foreach (int index in indices)
        {
            _next.CopyTo<TGenome>(scratch, _current, index);
            _scores[index] = _nextScores[scratch];
            if (_constrained) _violations[index] = _nextViolations[scratch];
        }
        UpdateBest();
        _elapsedTicks += Stopwatch.GetElapsedTime(start).Ticks;
    }

    /// <summary>Fills <paramref name="worst"/> with the indices of the worst individuals, worst first. Of equal ones the last are taken, so <see cref="BestIndex"/> comes last.</summary>
    private void SelectWorst(Span<int> worst)
    {
        int filled = 0;
        var scores = _scores;
        if (!_constrained)
        {
            for (int i = scores.Length - 1; i >= 0; i--)
            {
                double s = scores[i];
                if (filled == worst.Length && !(scores[worst[^1]] > s)) continue;
                int pos = filled < worst.Length ? filled++ : filled - 1;
                for (; pos > 0 && scores[worst[pos - 1]] > s; pos--) worst[pos] = worst[pos - 1];
                worst[pos] = i;
            }
            return;
        }
        var violations = _violations;
        for (int i = scores.Length - 1; i >= 0; i--)
        {
            if (filled == worst.Length && !SelectionMath.Better(scores, violations, worst[^1], i)) continue;
            int pos = filled < worst.Length ? filled++ : filled - 1;
            for (; pos > 0 && SelectionMath.Better(scores, violations, worst[pos - 1], i); pos--) worst[pos] = worst[pos - 1];
            worst[pos] = i;
        }
    }
}
