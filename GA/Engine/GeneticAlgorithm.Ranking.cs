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
        int filled = 0;
        var scores = _scores;
        if (!_constrained)
        {
            for (int i = 0; i < scores.Length; i++)
            {
                double s = scores[i];
                if (filled == k && !(s > scores[_elite[k - 1]])) continue;
                int pos = filled < k ? filled++ : k - 1;
                while (pos > 0 && s > scores[_elite[pos - 1]])
                {
                    _elite[pos] = _elite[pos - 1];
                    pos--;
                }
                _elite[pos] = i;
            }
            return;
        }
        var violations = _violations;
        for (int i = 0; i < scores.Length; i++)
        {
            if (filled == k && !SelectionMath.Better(scores, violations, i, _elite[k - 1])) continue;
            int pos = filled < k ? filled++ : k - 1;
            while (pos > 0 && SelectionMath.Better(scores, violations, i, _elite[pos - 1]))
            {
                _elite[pos] = _elite[pos - 1];
                pos--;
            }
            _elite[pos] = i;
        }
    }

    private void UpdateBest()
    {
        int best;
        double violation;
        if (!_constrained)
        {
            best = IndexOfMax(_scores);
            violation = 0;
        }
        else
        {
            best = 0;
            for (int i = 1; i < _scores.Length; i++)
                if (SelectionMath.Better(_scores, _violations, i, best)) best = i;
            violation = _violations[best];
        }
        _bestIndex = best;

        // Keep a copy of the best ever seen, replaced only by a strictly better one.
        double score = _scores[best];
        if (_hasBest && !(violation != _bestViolation ? violation < _bestViolation : score > _bestScore)) return;
        _current.CopyTo<TGenome>(best, _bestStore, 0);
        (_bestScore, _bestViolation, _hasBest, _bestGeneration) = (score, violation, true, Generation);
    }

    /// <summary>Index of the highest score, breaking ties towards the lowest index.</summary>
    internal static int IndexOfMax(ReadOnlySpan<double> scores)
    {
        int best = 0;
        double bestScore = scores[0];
        int i = 1;
        if (Vector.IsHardwareAccelerated && scores.Length >= Vector<double>.Count * 2 && !double.IsNaN(bestScore))
        {
            int width = Vector<double>.Count;
            var maxVals = new Vector<double>(bestScore);
            var maxIdx = Vector<long>.Zero;
            Span<long> seq = stackalloc long[Vector<long>.Count];
            for (int l = 0; l < width; l++) seq[l] = l;
            var curIdx = new Vector<long>(seq);
            var step = new Vector<long>(width);

            for (i = 0; i <= scores.Length - width; i += width)
            {
                var v = new Vector<double>(scores.Slice(i, width));
                var gt = Vector.GreaterThan(v, maxVals);
                maxVals = Vector.ConditionalSelect(gt, v, maxVals);
                maxIdx = Vector.ConditionalSelect(gt, curIdx, maxIdx);
                curIdx += step;
            }
            for (int l = 0; l < width; l++)
            {
                double val = maxVals[l];
                int idx = (int)maxIdx[l];
                if (val > bestScore || (val == bestScore && idx < best))
                {
                    bestScore = val;
                    best = idx;
                }
            }
        }
        for (; i < scores.Length; i++)
        {
            if (scores[i] > bestScore)
            {
                bestScore = scores[i];
                best = i;
            }
        }
        return best;
    }
}
