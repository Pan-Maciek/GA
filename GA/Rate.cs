using System.Globalization;

namespace GA;

/// <summary>
/// A probability that may change during a run, set through <see cref="GaOptions.MutationRate"/>. A plain number is a fixed
/// rate (<c>MutationRate = 0.02f</c>); <see cref="Decay"/> and <see cref="Stagnation"/> are built in, and deriving a
/// record from this type gives a custom one:
/// <code>
/// sealed record Pulse(float Low, float High) : Rate
/// {
///     public override float Get(in RateContext run) => run.Generation % 100 &lt; 10 ? High : Low;
/// }
/// </code>
/// </summary>
/// <remarks>
/// Hold only immutable parameters: one <see cref="GaOptions"/> may be shared by several engines. Seeded runs stay
/// reproducible as long as <see cref="Get"/> depends only on its argument.
/// </remarks>
public abstract record Rate
{
    /// <summary>
    /// The rate for the generation about to be bred, in [0, 1]. Called on one thread once per generation, and once more
    /// when the engine is created (with the same values as for the first generation).
    /// </summary>
    public abstract float Get(in RateContext run);

    /// <summary>A fixed rate. The range is checked when an engine is created.</summary>
    public static implicit operator Rate(float value) => new FixedRate(value);

    /// <summary>Changes linearly from <paramref name="from"/> to <paramref name="to"/>, then stays there. It may also rise.</summary>
    /// <param name="from">Rate of the first generation.</param>
    /// <param name="to">Rate after <paramref name="generations"/> generations.</param>
    /// <param name="generations">How long the change takes; <see cref="GaOptions.MaxGenerations"/> when null.</param>
    public static Rate Decay(float from, float to, int? generations = null) => new DecayRate(from, to, generations);

    /// <summary>
    /// <paramref name="normal"/> while the best individual keeps improving, <paramref name="stuck"/> once it has not improved
    /// for <paramref name="after"/> generations, and <paramref name="normal"/> again after the next improvement.
    /// </summary>
    public static Rate Stagnation(float normal, float stuck, int after) => new StagnationRate(normal, stuck, after);

    internal static float CheckProbability(float value, string paramName) => value >= 0f && value <= 1f // false for NaN
        ? value
        : throw new ArgumentOutOfRangeException(paramName, value, "Must be a probability in [0, 1].");
}

/// <summary>What a <see cref="Rate"/> sees of the run.</summary>
/// <param name="Generation">Generations completed so far: 0 while the first children are bred.</param>
/// <param name="MaxGenerations"><see cref="GaOptions.MaxGenerations"/>. A run may be given a different limit, so <paramref name="Generation"/> can exceed it.</param>
/// <param name="StagnantGenerations">Generations since the best individual last improved.</param>
/// <param name="GeneCount">Mutable units of the genome; a mutation rate of 1 / GeneCount mutates one unit per child on average.</param>
public readonly record struct RateContext(int Generation, int MaxGenerations, int StagnantGenerations, int GeneCount);

/// <summary>The same rate in every generation; converts implicitly from <c>float</c>.</summary>
public sealed record FixedRate(float Value) : Rate
{
    public override float Get(in RateContext run) => Value;

    public override string ToString() => Value.ToString("G3", CultureInfo.InvariantCulture);
}

/// <inheritdoc cref="Rate.Decay"/>
public sealed record DecayRate : Rate
{
    public DecayRate(float from, float to, int? generations = null)
    {
        From = CheckProbability(from, nameof(from));
        To = CheckProbability(to, nameof(to));
        if (generations is int n) ArgumentOutOfRangeException.ThrowIfLessThan(n, 1, nameof(generations));
        Generations = generations;
    }

    public float From { get; }
    public float To { get; }

    /// <summary>How long the change takes; <see cref="GaOptions.MaxGenerations"/> when null.</summary>
    public int? Generations { get; }

    public override float Get(in RateContext run)
    {
        int length = Generations ?? run.MaxGenerations;
        if (run.Generation >= length) return To;
        float t = (float)run.Generation / length;
        return Math.Clamp(From + (To - From) * t, Math.Min(From, To), Math.Max(From, To));
    }
}

/// <inheritdoc cref="Rate.Stagnation"/>
public sealed record StagnationRate : Rate
{
    public StagnationRate(float normal, float stuck, int after)
    {
        Normal = CheckProbability(normal, nameof(normal));
        Stuck = CheckProbability(stuck, nameof(stuck));
        ArgumentOutOfRangeException.ThrowIfLessThan(after, 1);
        After = after;
    }

    public float Normal { get; }
    public float Stuck { get; }

    /// <summary>Generations without improvement before <see cref="Stuck"/> applies.</summary>
    public int After { get; }

    public override float Get(in RateContext run) => run.StagnantGenerations >= After ? Stuck : Normal;
}
