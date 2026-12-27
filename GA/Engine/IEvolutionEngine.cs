namespace GA;

/// <summary>Common non-generic control interface shared by all evolutionary engines.</summary>
public interface IEvolutionEngine
{
    /// <summary>Generations (or batches) completed so far.</summary>
    int Generation { get; }

    /// <summary>Generations since the best solution or front/archive last improved.</summary>
    int StagnantGenerations { get; }

    /// <summary>Total wall-clock time spent inside initialization and <see cref="Step"/>.</summary>
    TimeSpan Elapsed { get; }

    /// <summary>Advances the engine by one generation (or batch).</summary>
    void Step();

    /// <summary>Runs until the engine's default budget or <paramref name="cancellationToken"/> ends it.</summary>
    StopReason Run(CancellationToken cancellationToken = default);

    /// <summary>Runs up to <paramref name="generations"/> generations or until <paramref name="cancellationToken"/> or <c>MaxDuration</c> ends it.</summary>
    StopReason Run(int generations, CancellationToken cancellationToken = default);
}

/// <summary>
/// Summary statistics of a population or archive at a single point in time.
/// Fitness values (<see cref="Best"/>, <see cref="Worst"/>, <see cref="Mean"/>, <see cref="StandardDeviation"/>,
/// <see cref="Median"/>) are computed over feasible individuals when any exist (otherwise over all individuals)
/// in natural problem units (not negated for <see cref="Goal.Minimize"/>).
/// </summary>
public readonly record struct PopulationStats(
    int Count,
    int FeasibleCount,
    double Best,
    double Worst,
    double Mean,
    double StandardDeviation,
    double Median,
    double BestViolation,
    double MeanViolation)
{
    /// <summary>Fraction of individuals satisfying all constraints in [0, 1] (0 when <see cref="Count"/> is 0).</summary>
    public double FeasibleFraction => Count > 0 ? (double)FeasibleCount / Count : 0.0;
}

/// <summary>Zero-allocation statistics helper shared across engines (reuses a caller-owned scratch array for median).</summary>
internal static class PopulationStatsCalculator
{
    public static int FindWorstIndex(ReadOnlySpan<double> canonicalScores, ReadOnlySpan<double> violations, bool constrained)
    {
        int n = canonicalScores.Length;
        int worst = 0;
        double worstScore = canonicalScores[0];
        double worstViol = constrained ? violations[0] : 0.0;
        for (int i = 1; i < n; i++)
        {
            double s = canonicalScores[i];
            double v = constrained ? violations[i] : 0.0;
            if (SelectionMath.IsBetterPair(worstScore, worstViol, s, v))
            {
                worst = i;
                worstScore = s;
                worstViol = v;
            }
        }
        return worst;
    }

    public static PopulationStats Compute(
        ReadOnlySpan<double> canonicalScores,
        ReadOnlySpan<double> violations,
        bool minimize,
        bool constrained,
        ref double[]? scratch)
    {
        int n = canonicalScores.Length;
        if (n == 0)
            return new(0, 0, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, double.PositiveInfinity, double.NaN);

        int feasible = 0;
        double bestViol = double.PositiveInfinity;
        double sumViol = 0.0;

        if (constrained)
        {
            for (int i = 0; i < n; i++)
            {
                double v = violations[i];
                if (v == 0.0) feasible++;
                if (v < bestViol) bestViol = v;
                sumViol += v;
            }
        }
        else
        {
            feasible = n;
            bestViol = 0.0;
        }

        bool feasibleOnly = constrained && feasible > 0;
        int capacity = canonicalScores.Length;
        if (scratch is null || scratch.Length < capacity)
            scratch = new double[capacity];

        int count = 0;
        double bestCanonical = double.NegativeInfinity;
        double worstCanonical = double.PositiveInfinity;
        double sum = 0.0;

        for (int i = 0; i < n; i++)
        {
            if (feasibleOnly && violations[i] > 0.0) continue;
            double canonical = canonicalScores[i];
            if (canonical > bestCanonical) bestCanonical = canonical;
            if (canonical < worstCanonical) worstCanonical = canonical;
            double natural = minimize ? -canonical : canonical;
            scratch[count++] = natural;
            sum += natural;
        }

        double mean = sum / count;
        double varSum = 0.0;
        for (int i = 0; i < count; i++)
        {
            double d = scratch[i] - mean;
            varSum += d * d;
        }
        double stdDev = Math.Sqrt(varSum / count);

        Array.Sort(scratch, 0, count);
        double median = (count & 1) == 1
            ? scratch[count >> 1]
            : 0.5 * (scratch[(count >> 1) - 1] + scratch[count >> 1]);

        double bestNatural = minimize ? -bestCanonical : bestCanonical;
        double worstNatural = minimize ? -worstCanonical : worstCanonical;
        return new(n, feasible, bestNatural, worstNatural, mean, stdDev, median, bestViol, constrained ? sumViol / n : 0.0);
    }

    public static PopulationStats ComputeIndexed(
        ReadOnlySpan<int> indices,
        ReadOnlySpan<double> canonicalScores,
        ReadOnlySpan<double> violations,
        bool minimize,
        bool constrained,
        ref double[]? scratch)
    {
        int n = indices.Length;
        if (n == 0)
            return new(0, 0, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, double.PositiveInfinity, double.NaN);

        int feasible = 0;
        double bestViol = double.PositiveInfinity;
        double sumViol = 0.0;

        if (constrained)
        {
            for (int k = 0; k < n; k++)
            {
                double v = violations[indices[k]];
                if (v == 0.0) feasible++;
                if (v < bestViol) bestViol = v;
                sumViol += v;
            }
        }
        else
        {
            feasible = n;
            bestViol = 0.0;
        }

        bool feasibleOnly = constrained && feasible > 0;
        int capacity = canonicalScores.Length;
        if (scratch is null || scratch.Length < capacity)
            scratch = new double[capacity];

        int count = 0;
        double bestCanonical = double.NegativeInfinity;
        double worstCanonical = double.PositiveInfinity;
        double sum = 0.0;

        for (int k = 0; k < n; k++)
        {
            int idx = indices[k];
            if (feasibleOnly && violations[idx] > 0.0) continue;
            double canonical = canonicalScores[idx];
            if (canonical > bestCanonical) bestCanonical = canonical;
            if (canonical < worstCanonical) worstCanonical = canonical;
            double natural = minimize ? -canonical : canonical;
            scratch[count++] = natural;
            sum += natural;
        }

        double mean = sum / count;
        double varSum = 0.0;
        for (int i = 0; i < count; i++)
        {
            double d = scratch[i] - mean;
            varSum += d * d;
        }
        double stdDev = Math.Sqrt(varSum / count);

        Array.Sort(scratch, 0, count);
        double median = (count & 1) == 1
            ? scratch[count >> 1]
            : 0.5 * (scratch[(count >> 1) - 1] + scratch[count >> 1]);

        double bestNatural = minimize ? -bestCanonical : bestCanonical;
        double worstNatural = minimize ? -worstCanonical : worstCanonical;
        return new(n, feasible, bestNatural, worstNatural, mean, stdDev, median, bestViol, constrained ? sumViol / n : 0.0);
    }
}
