namespace GA;

/// <summary>
/// Uniformly from the <see cref="GaOptions.EliteCount"/> individuals that are also carried over. Very greedy with
/// the usual small elite: raise <see cref="GaOptions.EliteCount"/> to keep diversity. Must be at least 1.
/// </summary>
public sealed record EliteSelection : ISelectionFactory
{
    public ISelection CreateSelector(int populationSize, int eliteCount)
    {
        if (eliteCount < 1)
            throw new ArgumentOutOfRangeException(nameof(GaOptions.EliteCount), eliteCount, "Elite selection needs at least one elite individual.");
        return new Selector();
    }

    private sealed class Selector : ISelection
    {
        public int Select(in SelectionContext population, int child, int parent, ref Rng rng)
            => population.Elite[rng.NextInt(population.Elite.Length)];
    }
}
