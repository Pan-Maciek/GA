using System.Runtime.CompilerServices;

namespace GA;

/// <summary>
/// A parent selection method, set through <see cref="GaOptions.Selection"/>. Implementations hold only immutable
/// parameters, because one <see cref="GaOptions"/> may be shared by several engines; per-run state lives in the
/// <see cref="IParentSelector"/> each engine creates.
/// </summary>
/// <remarks>
/// Independent of elitism: with every method the <see cref="GaOptions.EliteCount"/> best individuals are also
/// copied unchanged into the next generation.
/// </remarks>
public interface ISelection
{
    /// <summary>Creates the state for one engine. Throw here when the method cannot work with these sizes.</summary>
    /// <param name="populationSize">Number of individuals.</param>
    /// <param name="eliteCount">Individuals copied unchanged; <c>populationSize - eliteCount</c> children are bred per generation.</param>
    IParentSelector CreateSelector(int populationSize, int eliteCount);
}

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

/// <summary>What a selection method sees of the current generation.</summary>
public readonly ref struct SelectionContext
{
    internal SelectionContext(ReadOnlySpan<double> scores, ReadOnlySpan<double> violations, ReadOnlySpan<int> elite, bool hasConstraints, int generation)
    {
        Scores = scores;
        Violations = violations;
        Elite = elite;
        HasConstraints = hasConstraints;
        Generation = generation;
    }

    /// <summary>Canonical scores: higher is better, also for minimisation problems.</summary>
    public ReadOnlySpan<double> Scores { get; }

    /// <summary>Total constraint violations; 0 = feasible.</summary>
    public ReadOnlySpan<double> Violations { get; }

    /// <summary>Indices of the <see cref="GaOptions.EliteCount"/> best individuals, best first.</summary>
    public ReadOnlySpan<int> Elite { get; }

    /// <summary>When false every violation is 0 and comparing <see cref="Scores"/> is enough.</summary>
    public bool HasConstraints { get; }

    /// <summary>Generations completed so far: 0 while the first children are bred. For methods that change over time.</summary>
    public int Generation { get; }

    /// <summary>Whether individual <paramref name="a"/> beats <paramref name="b"/>: lower violation first, then higher score.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsBetter(int a, int b) => SelectionMath.Better(Scores, Violations, a, b);
}

/// <summary>The built-in selection methods, e.g. <c>o with { Selection = Selection.Truncation(0.3f) }</c>.</summary>
public static class Selection
{
    /// <inheritdoc cref="RouletteWheelSelection"/>
    public static RouletteWheelSelection RouletteWheel { get; } = new();

    /// <inheritdoc cref="StochasticUniversalSamplingSelection"/>
    public static StochasticUniversalSamplingSelection StochasticUniversalSampling { get; } = new();

    /// <inheritdoc cref="EliteSelection"/>
    public static EliteSelection Elite { get; } = new();

    /// <inheritdoc cref="TournamentSelection"/>
    /// <param name="size">Individuals per tournament, at least 1 (1 selects uniformly at random).</param>
    public static TournamentSelection Tournament(int size = 3) => new(size);

    /// <inheritdoc cref="RankSelection"/>
    /// <param name="pressure">Selective pressure in [1, 2]: the best individual weighs <c>pressure</c>, the worst <c>2 - pressure</c> (1 = uniform).</param>
    public static RankSelection Rank(float pressure = 2f) => new(pressure);

    /// <inheritdoc cref="TruncationSelection"/>
    /// <param name="fraction">Fraction in (0, 1] of the population that may become parents (rounded, at least one individual).</param>
    public static TruncationSelection Truncation(float fraction = 0.5f) => new(fraction);
}

/// <summary>Best of <see cref="Size"/> individuals drawn uniformly with replacement.</summary>
public sealed record TournamentSelection : ISelection
{
    public TournamentSelection(int size = 3)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(size, 1);
        Size = size;
    }

    /// <summary>Individuals per tournament.</summary>
    public int Size { get; }

    public IParentSelector CreateSelector(int populationSize, int eliteCount) => new Selector(Size);

    private sealed class Selector(int size) : IParentSelector
    {
        private readonly int _size = size;

        public int Select(in SelectionContext population, int child, int parent, ref Rng rng)
        {
            var scores = population.Scores;
            int best = rng.NextInt(scores.Length);
            if (!population.HasConstraints)
            {
                // Every violation is 0: skip that array, random reads into it would double the cache footprint.
                for (int k = 1; k < _size; k++)
                {
                    int c = rng.NextInt(scores.Length);
                    if (scores[c] > scores[best]) best = c;
                }
                return best;
            }
            for (int k = 1; k < _size; k++)
            {
                int c = rng.NextInt(scores.Length);
                if (population.IsBetter(c, best)) best = c;
            }
            return best;
        }
    }
}

/// <summary>
/// Fitness-proportionate: each parent is an independent spin of a wheel whose slices grow linearly from the
/// worst individual (0) to the best. Works for negative scores and both goals, but is sensitive to outliers.
/// </summary>
public sealed record RouletteWheelSelection : ISelection
{
    public IParentSelector CreateSelector(int populationSize, int eliteCount) => new Selector(populationSize);

    private sealed class Selector(int populationSize) : IParentSelector
    {
        private readonly double[] _wheel = new double[populationSize];

        public void Prepare(in SelectionContext population, ref Rng rng)
            => SelectionMath.BuildWheel(population.Scores, population.Violations, _wheel);

        public int Select(in SelectionContext population, int child, int parent, ref Rng rng)
            => SelectionMath.Spin(_wheel, ref rng);
    }
}

/// <summary>
/// The <see cref="RouletteWheelSelection"/> wheel read with equally spaced pointers, so the number of children each
/// individual is first parent of is its expected value rounded up or down. Crossover partners are sampled
/// the same way and paired at random.
/// </summary>
public sealed record StochasticUniversalSamplingSelection : ISelection
{
    public IParentSelector CreateSelector(int populationSize, int eliteCount) => new Selector(populationSize, populationSize - eliteCount);

    private sealed class Selector(int populationSize, int children) : IParentSelector
    {
        private readonly double[] _wheel = new double[populationSize];
        private readonly int[] _first = new int[children];
        private readonly int[] _second = new int[children];

        public void Prepare(in SelectionContext population, ref Rng rng)
        {
            SelectionMath.BuildWheel(population.Scores, population.Violations, _wheel);
            SelectionMath.SampleUniversal(_wheel, _first, ref rng);
            SelectionMath.SampleUniversal(_wheel, _second, ref rng);
            // Both samples are sorted: without this, parents would mostly mate with themselves.
            SelectionMath.Shuffle(_second, ref rng);
        }

        public int Select(in SelectionContext population, int child, int parent, ref Rng rng)
            => (parent == 0 ? _first : _second)[child];
    }
}

/// <summary>Uniformly from the best <see cref="Fraction"/> of the population.</summary>
public sealed record TruncationSelection : ISelection
{
    public TruncationSelection(float fraction = 0.5f)
    {
        if (!(fraction > 0f && fraction <= 1f)) // also rejects NaN
            throw new ArgumentOutOfRangeException(nameof(fraction), fraction, "Must be in (0, 1].");
        Fraction = fraction;
    }

    /// <summary>Fraction in (0, 1] of the population that may become parents (rounded, at least one individual).</summary>
    public float Fraction { get; }

    public IParentSelector CreateSelector(int populationSize, int eliteCount)
        => new Selector(populationSize, Math.Max(1, (int)Math.Round((double)populationSize * Fraction)));

    private sealed class Selector(int populationSize, int count) : IParentSelector
    {
        private readonly int[] _indices = new int[populationSize]; // the best _count come first
        private readonly int _count = count;

        public void Prepare(in SelectionContext population, ref Rng rng)
            => SelectionMath.PartitionBest(population.Scores, population.Violations, _indices, _count, ref rng);

        public int Select(in SelectionContext population, int child, int parent, ref Rng rng)
            => _indices[rng.NextInt(_count)];
    }
}

/// <summary>
/// Uniformly from the <see cref="GaOptions.EliteCount"/> individuals that are also carried over. Very greedy with
/// the usual small elite: raise <see cref="GaOptions.EliteCount"/> to keep diversity. Must be at least 1.
/// </summary>
public sealed record EliteSelection : ISelection
{
    public IParentSelector CreateSelector(int populationSize, int eliteCount)
    {
        if (eliteCount < 1)
            throw new ArgumentOutOfRangeException(nameof(GaOptions.EliteCount), eliteCount, "Elite selection needs at least one elite individual.");
        return new Selector();
    }

    private sealed class Selector : IParentSelector
    {
        public int Select(in SelectionContext population, int child, int parent, ref Rng rng)
            => population.Elite[rng.NextInt(population.Elite.Length)];
    }
}

/// <summary>
/// Linear ranking: each parent is an independent spin of a wheel whose weights depend only on an individual's rank,
/// going linearly from <c>2 - Pressure</c> for the worst to <see cref="Pressure"/> for the best (the average weight is 1).
/// Ranks follow the feasibility rules, and individuals that tie exactly share the average weight of their positions.
/// Insensitive to the scale and outliers of the scores, unlike <see cref="RouletteWheelSelection"/>.
/// </summary>
public sealed record RankSelection : ISelection
{
    public RankSelection(float pressure = 2f)
    {
        if (!(pressure >= 1f && pressure <= 2f)) // also rejects NaN
            throw new ArgumentOutOfRangeException(nameof(pressure), pressure, "Must be in [1, 2].");
        Pressure = pressure;
    }

    /// <summary>Selective pressure in [1, 2]: the best individual weighs <c>Pressure</c>, the worst <c>2 - Pressure</c> (1 = uniform).</summary>
    public float Pressure { get; }

    public IParentSelector CreateSelector(int populationSize, int eliteCount) => new Selector(populationSize, Pressure);

    private sealed class Selector(int populationSize, double pressure) : IParentSelector
    {
        private readonly double[] _wheel = new double[populationSize];
        private readonly int[] _order = new int[populationSize];
        private readonly double _pressure = pressure;

        public void Prepare(in SelectionContext population, ref Rng rng)
            => SelectionMath.BuildRankWheel(population.Scores, population.Violations, _pressure, _order, _wheel);

        public int Select(in SelectionContext population, int child, int parent, ref Rng rng)
            => SelectionMath.Spin(_wheel, ref rng);
    }
}
