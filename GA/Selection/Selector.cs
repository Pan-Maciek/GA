namespace GA;

/// <summary>Selects parents for one engine. Created by <see cref="Selection.CreateSelector"/>.</summary>
public abstract class Selector
{
    /// <summary>Population-wide work, called once per generation on a single thread before any <see cref="Select"/>.</summary>
    public virtual void Prepare(in SelectionContext population, ref Rng rng) { }

    /// <summary>
    /// Returns the parents of one child. Called concurrently: do not modify shared state, and use only
    /// <paramref name="rng"/> for randomness so that runs stay reproducible.
    /// </summary>
    /// <param name="population">The current generation.</param>
    /// <param name="child">Which child is bred, from 0 to the number of children - 1.</param>
    /// <param name="rng">The child's own generator.</param>
    public abstract Parents Select(in SelectionContext population, int child, ref Rng rng);
}
