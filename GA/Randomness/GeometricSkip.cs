
namespace GA;

/// <summary>
/// Draws the gap between successive successes of independent Bernoulli(rate) trials, so
/// low-rate mutation costs O(mutations) instead of O(genes) random numbers.
/// </summary>
public readonly struct GeometricSkip
{
    /// <summary>Returned by <see cref="Next"/> when no further element is selected.</summary>
    public const int Never = 1 << 30;

    /// <summary>
    /// Spans shorter than this are cheaper to mutate with one Bernoulli trial per element than
    /// with the exponential draws a <see cref="GeometricSkip"/> needs.
    /// </summary>
    internal const int BernoulliThreshold = 8;

    private readonly double _scale; // 1 / -log(1 - rate): an Exp(1) draw times this, rounded down, is the skip
    private readonly float _rate;
    private readonly byte _mode; // 0 = sample, 1 = every element, 2 = never

    public GeometricSkip(float rate)
    {
        _rate = rate;
        if (rate >= 1f) _mode = 1;
        else if (!(rate > 0f)) _mode = 2;
        else
        {
            // log(1 - rate) computed without cancellation: for tiny rates 1 - rate rounds to 1.
            double log = Log1p(-(double)rate);
            if (double.IsFinite(log) && log < 0) _scale = -1.0 / log;
            else _mode = 2;
        }
    }

    /// <summary>Per-element mutation probability this skip sampler was built for.</summary>
    public float Rate => _rate;

    internal bool IsEvery => _mode == 1;
    internal bool IsNever => _mode == 2;

    /// <summary>Returns <paramref name="cache"/> when it was already built for <paramref name="rate"/>; rebuilds and updates it otherwise.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static GeometricSkip Cached(ref GeometricSkip cache, float rate)
    {
        if (cache._rate == rate && (cache._mode != 0 || cache._scale != 0)) return cache;
        return cache = new GeometricSkip(rate);
    }

    /// <summary>Number of elements to skip before the next selected one, at most <see cref="Never"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int Next(ref Rng rng)
    {
        if (_mode != 0) return _mode == 1 ? 0 : Never;
        // P(skip ≥ k) = P(E ≥ k·λ) = e^(-k·λ) = (1 - rate)^k for E ~ Exp(1) and λ = -log(1 - rate): geometric.
        double skip = rng.NextExponential() * _scale;
        // Catches NaN, +Inf and anything that would not fit an int.
        if (!(skip < Never) || skip < 0) return Never;
        return (int)skip;
    }

    /// <summary>log(1 + x), accurate for small |x| (x &gt; -1).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static double Log1p(double x)
    {
        double u = 1.0 + x;
        if (u == 1.0) return x;
        // Corrects the rounding error of 1 + x (Goldberg, "What every computer scientist ...").
        return Math.Log(u) * (x / (u - 1.0));
    }
}
