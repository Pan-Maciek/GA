namespace GA;

public partial class GeneticAlgorithm<TGenome>
{
    private SelectionContext CreateSelectionContext() => new(_scores, Violations, _constrained, _ranking, Generation);

    /// <summary>Fills <see cref="_elite"/> with the indices of the top individuals (best first).</summary>
    private void SelectElite()
    {
        int k = _elite.Length;
        if (k == 0) return;
        if (k == 1)
        {
            _elite[0] = _bestIndex;
            return;
        }
        SelectionMath.SelectTop(_scores, _violations, _constrained, _elite);
    }

    private void UpdateBest()
    {
        int best;
        double violation;
        if (!_constrained)
        {
            best = SelectionMath.IndexOfMax(_scores);
            violation = 0;
        }
        else
        {
            best = 0;
            for (int i = 1; i < _scores.Length; i++)
                if (SelectionMath.IsBetterPair(_scores[i], _violations[i], _scores[best], _violations[best])) best = i;
            violation = _violations[best];
        }
        _bestIndex = best;

        // Keep a copy of the best ever seen, replaced only by a strictly better one.
        double score = _scores[best];
        if (_hasBest && !SelectionMath.IsBetterPair(score, violation, _bestScore, _bestViolation)) return;
        _current.CopyTo<TGenome>(best, _bestStore, 0);
        (_bestScore, _bestViolation, _hasBest, _bestGeneration) = (score, violation, true, Generation);
    }

    internal static int IndexOfMax(ReadOnlySpan<double> scores) => SelectionMath.IndexOfMax(scores);
}
