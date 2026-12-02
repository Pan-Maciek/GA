namespace GA;

public partial class GeneticAlgorithm<TGenome>
{
    private SelectionContext CreateSelectionContext() => new(_scores, _violations, _elite, _constrained, Generation);

    /// <summary>Fills <see cref="_elite"/> with the indices of the top individuals (best first).</summary>
    private void SelectElite()
    {
        int k = _elite.Length;
        if (k == 0) return;
        int filled = 0;
        for (int i = 0; i < _scores.Length; i++)
        {
            if (filled == k && !SelectionMath.Better(_scores, _violations, i, _elite[k - 1])) continue;
            int pos = filled < k ? filled++ : k - 1;
            while (pos > 0 && SelectionMath.Better(_scores, _violations, i, _elite[pos - 1]))
            {
                _elite[pos] = _elite[pos - 1];
                pos--;
            }
            _elite[pos] = i;
        }
    }

    private void UpdateBest()
    {
        int best = 0;
        for (int i = 1; i < _scores.Length; i++)
            if (SelectionMath.Better(_scores, _violations, i, best)) best = i;
        _bestIndex = best;

        // Keep a copy of the best ever seen, replaced only by a strictly better one.
        double violation = _violations[best], score = _scores[best];
        if (_hasBest && !(violation != _bestViolation ? violation < _bestViolation : score > _bestScore)) return;
        _current.CopyTo(best, _bestStore, 0);
        (_bestScore, _bestViolation, _hasBest, _bestGeneration) = (score, violation, true, Generation);
    }
}
