namespace GA;

/// <summary>How weights are turned into parents. Both avoid pairing an individual with itself.</summary>
public enum Sampling
{
    /// <summary>
    /// Stochastic universal sampling: equally spaced pointers, so the number of children an individual is first parent of is
    /// its expected value rounded up or down. Partners are sampled the same way and paired at random.
    /// An individual with more than about half of the weight still meets itself.
    /// </summary>
    Universal,

    /// <summary>Every child spins the wheel on its own. More noise; the partner is drawn from the weights of all others.</summary>
    Independent,
}
