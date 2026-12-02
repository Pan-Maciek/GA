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
