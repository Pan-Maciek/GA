using System.Globalization;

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

/// <summary>The built-in rates, e.g. <c>o with { MutationRate = Rate.Fixed(0.02f) }</c>.</summary>
public static class Rate
{
    /// <inheritdoc cref="FixedRate"/>
    public static FixedRate Fixed(float value) => new(value);

    /// <inheritdoc cref="DecayRate"/>
    /// <param name="from">Rate of the first generation.</param>
    /// <param name="to">Rate after <paramref name="generations"/> generations.</param>
    /// <param name="generations">How long the change takes; <see cref="GaOptions.MaxGenerations"/> when null.</param>
    public static DecayRate Decay(float from, float to, int? generations = null) => new(from, to, generations);

    /// <inheritdoc cref="StagnationRate"/>
    public static StagnationRate Stagnation(float normal, float stuck, int after) => new(normal, stuck, after);

    internal static float CheckProbability(float value, string paramName) => value >= 0f && value <= 1f // false for NaN
        ? value
        : throw new ArgumentOutOfRangeException(paramName, value, "Must be a probability in [0, 1].");
}

/// <summary>What an <see cref="IRate"/> sees of the run.</summary>
/// <param name="Generation">Generations completed so far: 0 while the first children are bred.</param>
/// <param name="MaxGenerations"><see cref="GaOptions.MaxGenerations"/>. A run may be given a different limit, so <paramref name="Generation"/> can exceed it.</param>
/// <param name="StagnantGenerations">Generations since the best individual last improved.</param>
/// <param name="GeneCount">Mutable units of the genome; a mutation rate of 1 / GeneCount mutates one unit per child on average.</param>
public readonly record struct RateContext(int Generation, int MaxGenerations, int StagnantGenerations, int GeneCount);

/// <summary>The same rate in every generation.</summary>
public sealed record FixedRate : IRate
{
    public FixedRate(float value) => Value = Rate.CheckProbability(value, nameof(value));

    public float Value { get; }

    public float Get(in RateContext run) => Value;

    public override string ToString() => Value.ToString("G3", CultureInfo.InvariantCulture);
}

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
