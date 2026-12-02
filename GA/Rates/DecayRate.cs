namespace GA;

/// <summary>Changes linearly from <see cref="From"/> to <see cref="To"/>, then stays there. It may also rise.</summary>
public sealed record DecayRate : IRate
{
    public DecayRate(float from, float to, int? generations = null)
    {
        From = Rate.CheckProbability(from, nameof(from));
        To = Rate.CheckProbability(to, nameof(to));
        if (generations is int n) ArgumentOutOfRangeException.ThrowIfLessThan(n, 1, nameof(generations));
        Generations = generations;
    }

    public float From { get; }
    public float To { get; }

    /// <summary>How long the change takes; <see cref="GaOptions.MaxGenerations"/> when null.</summary>
    public int? Generations { get; }

    public float Get(in RateContext run)
    {
        int length = Generations ?? run.MaxGenerations;
        if (run.Generation >= length) return To;
        float t = (float)run.Generation / length;
        return Math.Clamp(From + (To - From) * t, Math.Min(From, To), Math.Max(From, To));
    }
}
