namespace GA;

/// <summary>
/// A probability that may change during a run, set through <see cref="GaOptions.MutationRate"/>: one of the rates in
/// <see cref="Rate"/> or a custom implementation:
/// <code>
/// sealed record Pulse(float Low, float High) : IRate
/// {
///     public float Get(in RateContext run) => run.Generation % 100 &lt; 10 ? High : Low;
/// }
/// </code>
/// </summary>
/// <remarks>
/// Hold only immutable parameters: one <see cref="GaOptions"/> may be shared by several engines. Seeded runs stay
/// reproducible as long as <see cref="Get"/> depends only on its argument.
/// </remarks>
public interface IRate
{
    /// <summary>
    /// The rate for the generation about to be bred, in [0, 1]. Called on one thread once per generation, and once more
    /// when the engine is created (with the same values as for the first generation).
    /// </summary>
    float Get(in RateContext run);
}
