namespace GA;

public partial class GeneticAlgorithm<TGenome>
{
    private const int FewChildren = 32; // up to this many, finding the worst parents is cheaper than sorting all of them

    private readonly PopulationRanking? _childRanking; // only with Replacement.Plus

    /// <summary>
    /// Puts the children that are among the best PopulationSize of parents and children in the place of the parents that are
    /// not. The best child meets the worst parent, the second best the second worst, and so on until a parent wins.
    /// </summary>
    private void ReplaceWorstParents(PopulationRanking childRanking)
    {
        int n = _scores.Length, children = _nextScores.Length, pairs = Math.Min(n, children);
        childRanking.Invalidate();
        var childOrder = childRanking.Get(_nextScores, _constrained ? _nextViolations : ZeroViolations.Get(children)); // worst first
        Span<int> few = stackalloc int[FewChildren];
        scoped ReadOnlySpan<int> worstParents;
        if (pairs <= FewChildren)
        {
            SelectionMath.SelectWorst(_scores, _violations, _constrained, few[..pairs]);
            worstParents = few[..pairs];
        }
        else
        {
            worstParents = _ranking.Get(_scores, Violations);
        }

        for (int k = 0; k < pairs; k++)
        {
            int child = childOrder[children - 1 - k], parent = worstParents[k];
            bool parentWins = _constrained
                ? SelectionMath.IsBetterPair(_scores[parent], _violations[parent], _nextScores[child], _nextViolations[child])
                : SelectionMath.IsBetterScore(_scores[parent], _nextScores[child]);
            if (parentWins) break;
            _next.CopyTo<TGenome>(child, _current, parent);
            _scores[parent] = _nextScores[child];
            if (_constrained) _violations[parent] = _nextViolations[child];
        }
    }
}
