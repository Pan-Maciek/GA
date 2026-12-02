namespace GA;

/// <summary>
/// How parents are chosen, set through <see cref="GaOptions.Selection"/>: one of the methods below, e.g.
/// <c>o with { Selection = Selection.Rank(1.8) }</c>, or a derived record.
/// </summary>
/// <remarks>
/// Holds only immutable parameters, because one <see cref="GaOptions"/> may be shared by several engines; per-run state
/// lives in the <see cref="Selector"/> each engine creates. Independent of elitism: with every method the
/// <see cref="GaOptions.EliteCount"/> best individuals are also copied unchanged into the next generation.
/// </remarks>
public abstract record Selection
{
    /// <summary>Creates the state for one engine. Throw here when the method cannot work with these sizes.</summary>
    public abstract Selector CreateSelector(in SelectionSetup setup);

    /// <summary>Each parent is the best of <paramref name="size"/> random individuals. Cheap, parallel and insensitive to the scale of the scores.</summary>
    /// <param name="size">
    /// Individuals per tournament, at least 1 (1 selects uniformly at random). 2.5 means 2 or 3, each half of the time.
    /// </param>
    /// <param name="replacement">
    /// When false, individuals are dealt to the tournaments from shuffled decks, so over both parents all of them take part
    /// equally often (give or take one). Less sampling noise, but needs a serial shuffle per generation.
    /// </param>
    public static Selection Tournament(double size = 3, bool replacement = true) => new TournamentSelection(size, replacement);

    /// <summary>Uniformly from the best <paramref name="fraction"/> of the population.</summary>
    /// <param name="fraction">In (0, 1], rounded to at least one individual. For a fixed number of individuals use <see cref="Best"/>.</param>
    public static Selection Truncation(double fraction = 0.5) => new TruncationSelection(fraction);

    /// <summary>Uniformly from the <paramref name="count"/> best individuals.</summary>
    /// <param name="count">In [1, population size].</param>
    public static Selection Best(int count) => new TruncationSelection(count);

    /// <summary>
    /// Linear ranking: weights go linearly from <c>2 - pressure</c> for the worst individual to <paramref name="pressure"/> for the best.
    /// Ranks follow the feasibility rules, and exact ties share the average weight. Insensitive to the scale and outliers of the scores.
    /// </summary>
    /// <param name="pressure">In [1, 2]; 1 is uniform. With <see cref="Sampling.Independent"/>, 2 behaves like the much cheaper <c>Tournament(2)</c>.</param>
    /// <param name="sampling">How the weights are turned into parents.</param>
    public static Selection Rank(double pressure = 2, Sampling sampling = Sampling.Universal) => new WeightedSelection(new RankWeighting(pressure), sampling);

    /// <summary>
    /// Fitness-proportionate (roulette wheel): weights grow linearly from the worst individual (0) to the best. Works for negative
    /// scores and both goals, but one outlier can make it nearly random or nearly deterministic: prefer <see cref="Rank"/> then.
    /// </summary>
    /// <param name="sampling">How the weights are turned into parents.</param>
    public static Selection Proportional(Sampling sampling = Sampling.Universal) => new WeightedSelection(new ProportionalWeighting(), sampling);

    /// <summary>
    /// Like <see cref="Proportional"/>, but weights are measured in standard deviations from the mean: the mean weighs 1, and
    /// <paramref name="deviations"/> below it 0. One very good outlier no longer takes over. One very bad outlier
    /// still hides the differences between all others: prefer <see cref="Rank"/> then.
    /// </summary>
    /// <param name="deviations">Positive; smaller is greedier.</param>
    /// <param name="sampling">How the weights are turned into parents.</param>
    public static Selection SigmaScaled(double deviations = 2, Sampling sampling = Sampling.Universal) => new WeightedSelection(new SigmaWeighting(deviations), sampling);
}
