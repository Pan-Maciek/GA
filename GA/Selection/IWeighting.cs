namespace GA;

/// <summary>Gives every individual a weight; parents are selected in proportion to it. Combined with a <see cref="Sampling"/> by <see cref="WeightedSelection"/>.</summary>
/// <remarks>Implementations hold only immutable parameters, because several engines may share one.</remarks>
internal interface IWeighting
{
    /// <summary>Called once per generation, on a single thread.</summary>
    /// <param name="population">The current generation.</param>
    /// <param name="weights">
    /// One weight per individual; implementations must write every element. Only their ratios matter. Negative and NaN count as 0;
    /// when all are 0, selection is uniform. The sum must be finite.
    /// </param>
    void Fill(in SelectionContext population, Span<double> weights);
}
