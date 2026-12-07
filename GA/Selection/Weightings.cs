namespace GA;

/// <summary>See <see cref="Selection.Rank"/>.</summary>
internal sealed record RankWeighting : IWeighting
{
    public RankWeighting(double pressure)
    {
        if (!(pressure >= 1 && pressure <= 2)) // also rejects NaN
            throw new ArgumentOutOfRangeException(nameof(pressure), pressure, "Must be in [1, 2].");
        Pressure = pressure;
    }

    public double Pressure { get; }

    public void Fill(in SelectionContext population, Span<double> weights)
    {
        var order = population.WorstToBest;
        ReadOnlySpan<double> scores = population.Scores;
        int n = order.Length;
        double low = 2 - Pressure, step = n > 1 ? (2 * Pressure - 2) / (n - 1) : 0;
        if (!population.HasConstraints)
        {
            for (int p = 0; p < n;)
            {
                int first = order[p], q = p + 1;
                double firstScore = scores[first];
                while (q < n && scores[order[q]] == firstScore) q++;
                double weight = n > 1 ? low + step * (p + q - 1) * 0.5 : 1;
                for (int k = p; k < q; k++) weights[order[k]] = weight;
                p = q;
            }
            return;
        }
        ReadOnlySpan<double> violations = population.Violations;
        for (int p = 0; p < n;)
        {
            int first = order[p], q = p + 1;
            while (q < n && violations[order[q]] == violations[first] && scores[order[q]] == scores[first]) q++;
            double weight = n > 1 ? low + step * (p + q - 1) * 0.5 : 1; // the weight at the mean position of the tie
            for (int k = p; k < q; k++) weights[order[k]] = weight;
            p = q;
        }
    }
}

/// <summary>See <see cref="Selection.Proportional"/>.</summary>
internal sealed record ProportionalWeighting : IWeighting
{
    public void Fill(in SelectionContext population, Span<double> weights)
        => SelectionMath.FillByScore(population.Scores, population.Violations, population.HasConstraints, weights, deviations: null);
}

/// <summary>See <see cref="Selection.SigmaScaled"/>.</summary>
internal sealed record SigmaWeighting : IWeighting
{
    public SigmaWeighting(double deviations)
    {
        if (!(deviations > 0 && double.IsFinite(deviations))) // also rejects NaN
            throw new ArgumentOutOfRangeException(nameof(deviations), deviations, "Must be positive and finite.");
        Deviations = deviations;
    }

    public double Deviations { get; }

    public void Fill(in SelectionContext population, Span<double> weights)
        => SelectionMath.FillByScore(population.Scores, population.Violations, population.HasConstraints, weights, Deviations);
}
