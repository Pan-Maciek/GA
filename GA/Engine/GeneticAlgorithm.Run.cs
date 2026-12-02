namespace GA;

public partial class GeneticAlgorithm<TGenome>
{
    /// <summary>Runs <see cref="GaOptions.MaxGenerations"/> generations; see <see cref="Run(int, CancellationToken)"/>.</summary>
    public StopReason Run(CancellationToken cancellationToken = default) => Run(Options.MaxGenerations, cancellationToken);

    /// <summary>
    /// Runs until <paramref name="stop"/> returns true or <see cref="GaOptions.MaxGenerations"/> is reached; see
    /// <see cref="Run(int, Func{GeneticAlgorithm{TGenome}, bool}, CancellationToken)"/>.
    /// </summary>
    public StopReason Run(Func<GeneticAlgorithm<TGenome>, bool> stop, CancellationToken cancellationToken = default)
        => Run(Options.MaxGenerations, stop, cancellationToken);

    /// <summary>
    /// Runs up to <paramref name="generations"/> generations, stopping early once <see cref="Elapsed"/> reaches
    /// <see cref="GaOptions.MaxDuration"/> or <paramref name="cancellationToken"/> is cancelled. Both are checked before
    /// each generation and a generation is never interrupted, so a run can overshoot by one generation. The time budget
    /// belongs to the engine, not to a call: once it is used up, further <c>Run</c> calls return immediately.
    /// <see cref="Step"/> ignores it.
    /// </summary>
    /// <returns>Why the run ended. Cancellation does not throw: <see cref="Best"/> is valid and the run can be continued.</returns>
    public StopReason Run(int generations, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(generations);
        return RunCore(generations, null, cancellationToken);
    }

    /// <summary>
    /// Runs until <paramref name="stop"/> returns true, <paramref name="maxGenerations"/> is reached, the
    /// <see cref="GaOptions.MaxDuration"/> budget is used up or <paramref name="cancellationToken"/> is cancelled
    /// (see <see cref="Run(int, CancellationToken)"/>). <paramref name="stop"/> is called before each generation and
    /// once more after the last one.
    /// </summary>
    /// <returns>Why the run ended; when several reasons apply, the first in the order of <see cref="StopReason"/>.</returns>
    public StopReason Run(int maxGenerations, Func<GeneticAlgorithm<TGenome>, bool> stop, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxGenerations);
        ArgumentNullException.ThrowIfNull(stop);
        return RunCore(maxGenerations, stop, cancellationToken);
    }


    private StopReason RunCore(int generations, Func<GeneticAlgorithm<TGenome>, bool>? stop, CancellationToken cancellationToken)
    {
        for (int i = 0; ; i++)
        {
            if (stop is not null && stop(this)) return StopReason.Condition;
            if (cancellationToken.IsCancellationRequested) return StopReason.Canceled;
            if (OutOfTime()) return StopReason.MaxDuration;
            if (i >= generations) return StopReason.MaxGenerations;
            Step();
        }
    }

    private bool OutOfTime() => Options.MaxDuration is TimeSpan max && _elapsedTicks >= max.Ticks;
}
