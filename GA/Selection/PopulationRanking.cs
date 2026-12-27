namespace GA;

/// <summary>The sorted order of one generation, computed on demand. Allocates its buffers on first use only.</summary>
internal sealed class PopulationRanking(bool hasConstraints)
{
    private readonly bool _hasConstraints = hasConstraints;
    private readonly Lock _lock = new();
    private int[] _order = [];
    private double[] _keys = [];
    private volatile bool _valid;

    /// <summary>Called when a new generation is about to be selected from.</summary>
    public void Invalidate() => _valid = false;

    /// <summary>Pre-allocates internal ranking buffers for up to <paramref name="capacity"/> individuals.</summary>
    internal void EnsureCapacity(int capacity)
    {
        if (_order.Length < capacity)
            (_order, _keys) = (new int[capacity], new double[capacity]);
    }

    public ReadOnlySpan<int> Get(ReadOnlySpan<double> scores, ReadOnlySpan<double> violations)
        => GetOrderArray(scores, violations);

    internal int[] GetOrderArray(ReadOnlySpan<double> scores, ReadOnlySpan<double> violations)
    {
        if (_valid) return _order;
        lock (_lock)
        {
            if (!_valid) Sort(scores, violations);
            _valid = true;
        }
        return _order;
    }

    /// <summary>
    /// Like <see cref="GetOrderArray"/>, but only the last <paramref name="top"/> entries are meaningful: the best
    /// individuals, worst of them first. Sorting those alone is much cheaper than sorting the population.
    /// </summary>
    internal int[] GetTopOrderArray(ReadOnlySpan<double> scores, ReadOnlySpan<double> violations, int top)
    {
        int n = scores.Length;
        if (_hasConstraints || top >= n / 2) return GetOrderArray(scores, violations);
        if (_order.Length < n) (_order, _keys) = (new int[n], new double[n]);

        // NaN is the worst score, as in the full sort; as -infinity it also compares consistently while selecting.
        for (int i = 0; i < n; i++) _keys[i] = double.IsNaN(scores[i]) ? double.NegativeInfinity : scores[i];
        double threshold = KthLargest(_keys.AsSpan(0, n), top);

        // Gather everyone at or above the threshold (more than top only on ties) at the end, then sort that block.
        int start = n;
        for (int i = n - 1; i >= 0; i--)
        {
            double s = scores[i];
            if ((double.IsNaN(s) ? double.NegativeInfinity : s) >= threshold) _order[--start] = i;
        }
        for (int p = start; p < n; p++) _keys[p] = scores[_order[p]];
        _keys.AsSpan(start, n - start).Sort(_order.AsSpan(start, n - start));
        _valid = false; // the head of the array is stale
        return _order;
    }

    /// <summary>The <paramref name="k"/>-th largest of <paramref name="values"/> (quickselect; reorders them, no NaN).</summary>
    private static double KthLargest(Span<double> values, int k)
    {
        int target = values.Length - k, lo = 0, hi = values.Length - 1;
        // Median-of-three can be driven quadratic by an adversarial order, so give up and sort after too many rounds.
        for (int rounds = 2 * System.Numerics.BitOperations.Log2((uint)values.Length) + 8; lo < hi && rounds > 0; rounds--)
        {
            double a = values[lo], b = values[lo + (hi - lo) / 2], c = values[hi];
            double pivot = Math.Max(Math.Min(a, b), Math.Min(Math.Max(a, b), c));
            int below = Partition(values, lo, hi, pivot, orEqual: false);
            if (target < below) hi = below - 1;
            else if (below > lo) lo = below;
            else
            {
                // Nothing is below the pivot: split off the values equal to it, so that ties cannot stall the search.
                int equal = Partition(values, lo, hi, pivot, orEqual: true);
                if (target < equal) return pivot;
                lo = equal;
            }
        }
        if (lo < hi) values.Slice(lo, hi - lo + 1).Sort();
        return values[target];
    }

    /// <summary>
    /// Moves the values of [<paramref name="lo"/>, <paramref name="hi"/>] below the pivot (or equal to it) to the front
    /// and returns the index after them. Without a branch on the comparison: on random scores it would mispredict half the time.
    /// </summary>
    private static int Partition(Span<double> values, int lo, int hi, double pivot, bool orEqual)
    {
        int store = lo;
        for (int i = lo; i <= hi; i++)
        {
            double v = values[i];
            values[i] = values[store];
            values[store] = v;
            bool front = orEqual ? v <= pivot : v < pivot;
            store += Unsafe.BitCast<bool, byte>(front);
        }
        return store;
    }

    private void Sort(ReadOnlySpan<double> scores, ReadOnlySpan<double> violations)
    {
        int n = scores.Length;
        if (_order.Length < n) (_order, _keys) = (new int[n], new double[n]);
        for (int i = 0; i < n; i++) _order[i] = i;
        if (!_hasConstraints)
        {
            scores.CopyTo(_keys);
            _keys.AsSpan(0, n).Sort(_order.AsSpan(0, n));
            return;
        }

        // Most violating first, then by score within equal violations.
        for (int i = 0; i < n; i++) _keys[i] = -violations[i];
        _keys.AsSpan(0, n).Sort(_order.AsSpan(0, n));
        for (int p = 0; p < n;)
        {
            int q = p + 1;
            while (q < n && _keys[q] == _keys[p]) q++;
            if (q - p > 1)
            {
                for (int k = p; k < q; k++) _keys[k] = scores[_order[k]];
                _keys.AsSpan(p, q - p).Sort(_order.AsSpan(p, q - p));
            }
            p = q;
        }
    }
}
