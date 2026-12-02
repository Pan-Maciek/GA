namespace GA;

/// <summary>
/// <see cref="Normal"/> while the best individual keeps improving, <see cref="Stuck"/> once it has not improved for
/// <see cref="After"/> generations, and <see cref="Normal"/> again after the next improvement.
/// </summary>
public sealed record StagnationRate : IRate
{
    public StagnationRate(float normal, float stuck, int after)
    {
        Normal = Rate.CheckProbability(normal, nameof(normal));
        Stuck = Rate.CheckProbability(stuck, nameof(stuck));
        ArgumentOutOfRangeException.ThrowIfLessThan(after, 1);
        After = after;
    }

    public float Normal { get; }
    public float Stuck { get; }

    /// <summary>Generations without improvement before <see cref="Stuck"/> applies.</summary>
    public int After { get; }

    public float Get(in RateContext run) => run.StagnantGenerations >= After ? Stuck : Normal;
}
