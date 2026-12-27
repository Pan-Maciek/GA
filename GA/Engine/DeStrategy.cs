namespace GA;

/// <summary>Mutation and recombination strategy used by <see cref="DifferentialEvolution{TGenome}"/>.</summary>
public enum DeStrategy
{
    /// <summary>
    /// <c>DE/current-to-pbest/1/bin</c> (JADE/SHADE): <c>v = x_i + F * (x_pbest - x_i) + F * (x_r1 - x_r2)</c>, where
    /// <c>x_pbest</c> is drawn uniformly from the top fraction of the population and <c>x_r2</c> may come from the external archive.
    /// Strong default across both separable and non-separable continuous landscapes.
    /// </summary>
    CurrentToPBest1,

    /// <summary><c>DE/rand/1/bin</c>: <c>v = x_r0 + F * (x_r1 - x_r2)</c>. Classic exploratory strategy.</summary>
    Rand1,

    /// <summary><c>DE/best/1/bin</c>: <c>v = x_best + F * (x_r1 - x_r2)</c>. Fast greedy convergence on unimodal landscapes.</summary>
    Best1,

    /// <summary><c>DE/current-to-best/1/bin</c>: <c>v = x_i + F * (x_best - x_i) + F * (x_r1 - x_r2)</c>.</summary>
    CurrentToBest1,
}
