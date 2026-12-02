namespace GA;

/// <summary>What a selection method can rely on for the whole life of an engine; see <see cref="Selection.CreateSelector"/>.</summary>
/// <param name="Population">Number of individuals.</param>
/// <param name="Children">Children bred per generation: the population without the elite.</param>
/// <param name="HasConstraints">When false every violation is 0 and comparing scores is enough.</param>
/// <param name="MaxGenerations">
/// <see cref="GaOptions.MaxGenerations"/>, for methods that change during the run. Only the configured budget: a run can stop earlier
/// or go on longer, so <see cref="SelectionContext.Generation"/> may exceed it. It can be 0.
/// </param>
public readonly record struct SelectionSetup(int Population, int Children, bool HasConstraints, int MaxGenerations);
