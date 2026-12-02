namespace GA;

/// <summary>Selects parents for one engine.</summary>
public interface IParentSelector
{
    /// <summary>Population-wide work, called once per generation on a single thread before any <see cref="Select"/>.</summary>
    void Prepare(in SelectionContext population, ref Rng rng) { }

    /// <summary>
    /// Returns the index of a parent. Called concurrently: do not modify shared state, and use only
    /// <paramref name="rng"/> for randomness so that runs stay reproducible.
    /// </summary>
    /// <param name="population">The current generation.</param>
    /// <param name="child">Which child is bred, from 0 to population size - elite count - 1.</param>
    /// <param name="parent">0 for the first parent, 1 for the crossover partner (only requested when crossover happens).</param>
    /// <param name="rng">The child's own generator.</param>
    int Select(in SelectionContext population, int child, int parent, ref Rng rng);
}
