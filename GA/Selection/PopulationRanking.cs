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

    private void Sort(ReadOnlySpan<double> scores, ReadOnlySpan<double> violations)
    {
        int n = scores.Length;
        if (_order.Length != n) (_order, _keys) = (new int[n], new double[n]);
        for (int i = 0; i < n; i++) _order[i] = i;
        if (!_hasConstraints)
        {
            scores.CopyTo(_keys);
            _keys.AsSpan().Sort(_order.AsSpan());
            return;
        }

        // Most violating first, then by score within equal violations.
        for (int i = 0; i < n; i++) _keys[i] = -violations[i];
        _keys.AsSpan().Sort(_order.AsSpan());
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
