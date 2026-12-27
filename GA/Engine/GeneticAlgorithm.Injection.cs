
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

    /// <summary>Copies the top <paramref name="count"/> individuals and their canonical scores/violations into <paramref name="destination"/>. Allocates nothing up to 64.</summary>
    internal void ExportTop(PopulationStorage destination, int destinationOffset, double[] scores, double[] violations, int count)
    {
        if (count == 1)
        {
            _bestStore.CopyTo<TGenome>(0, destination, destinationOffset);
            scores[destinationOffset] = _bestScore;
            violations[destinationOffset] = _bestViolation;
            return;
        }

        Span<int> top = count <= 64 ? stackalloc int[count] : new int[count];
        SelectTop(top);
        int written = 0;
        // With EliteCount == 0, Best may be strictly better than every individual in the current generation.
        int bestCurrent = top[0];
        double currentViolation = _constrained ? _violations[bestCurrent] : 0;
        if (_hasBest && (_bestViolation != currentViolation ? _bestViolation < currentViolation : _bestScore > _scores[bestCurrent]))
        {
            _bestStore.CopyTo<TGenome>(0, destination, destinationOffset);
            scores[destinationOffset] = _bestScore;
            violations[destinationOffset] = _bestViolation;
            written = 1;
        }
        for (int k = 0; written < count; k++, written++)
        {
            int idx = top[k];
            int slot = destinationOffset + written;
            _current.CopyTo<TGenome>(idx, destination, slot);
            scores[slot] = _scores[idx];
            violations[slot] = _constrained ? _violations[idx] : 0;
        }
    }

    /// <summary>Replaces the worst individuals with already-evaluated migrants from a peer island sharing the same problem. Allocates nothing up to 64.</summary>
    internal void ImportMigrants(PopulationStorage source, ReadOnlySpan<int> sourceSlots, ReadOnlySpan<double> scores, ReadOnlySpan<double> violations)
    {
        int count = sourceSlots.Length;
        if (count == 0) return;
        Span<int> worst = count <= 64 ? stackalloc int[count] : new int[count];
        SelectWorst(worst);
        for (int k = 0; k < count; k++)
        {
            int dst = worst[k];
            int src = sourceSlots[k];
            source.CopyTo<TGenome>(src, _current, dst);
            _scores[dst] = scores[src];
            if (_constrained) _violations[dst] = violations[src];
        }
        UpdateBest();
    }

    /// <summary>Fills <paramref name="top"/> with the indices of the best individuals, best first.</summary>
    private void SelectTop(Span<int> top)
    {
        int filled = 0;
        var scores = _scores;
        if (!_constrained)
        {
            for (int i = 0; i < scores.Length; i++)
            {
                double s = scores[i];
                if (filled == top.Length && !(s > scores[top[^1]])) continue;
                int pos = filled < top.Length ? filled++ : filled - 1;
                for (; pos > 0 && s > scores[top[pos - 1]]; pos--) top[pos] = top[pos - 1];
                top[pos] = i;
            }
            return;
        }
        var violations = _violations;
        for (int i = 0; i < scores.Length; i++)
        {
            if (filled == top.Length && !SelectionMath.Better(scores, violations, i, top[^1])) continue;
            int pos = filled < top.Length ? filled++ : filled - 1;
            for (; pos > 0 && SelectionMath.Better(scores, violations, i, top[pos - 1]); pos--) top[pos] = top[pos - 1];
            top[pos] = i;
        }
    }
}
