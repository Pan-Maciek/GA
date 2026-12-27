namespace GA;

/// <summary>
/// Scores genomes with a scalar fitness and one or more behavioral descriptors for Quality-Diversity illumination
/// (<see cref="MapElites{TGenome}"/>). Implemented by the source generator for every <see cref="ProblemAttribute"/>
/// class whose <see cref="EvaluateAttribute"/> method returns a struct with one <see cref="FitnessAttribute"/> and
/// one or more <see cref="DescriptorAttribute"/> members.
/// </summary>
/// <remarks>
/// Inherits <see cref="IProblem{TGenome}"/>, so the same problem instance works in single-objective engines
/// (<see cref="GeneticAlgorithm{TGenome}"/>, <see cref="DifferentialEvolution{TGenome}"/>, <see cref="IslandModel{TGenome}"/>)
/// as well as <see cref="MapElites{TGenome}"/>. Descriptor values are laid out row-major in <c>descriptors</c>:
/// individual <c>i</c>, descriptor <c>d</c> lives at <c>descriptors[i * DescriptorCount + d]</c>.
/// </remarks>
public interface IQualityDiversityProblem<TGenome> : IProblem<TGenome>
    where TGenome : IGenome<TGenome>, allows ref struct
{
    /// <summary>Number of behavioral descriptor dimensions (at least 1).</summary>
    int DescriptorCount { get; }

    /// <summary>Bounds and default bin counts of each descriptor axis, in declaration order.</summary>
    ReadOnlySpan<DescriptorAxis> Descriptors { get; }

    /// <summary>
    /// Evaluates canonical fitness scores (higher is better, NaN mapped to -∞), row-major behavioral descriptors
    /// (<c>descriptors[i * DescriptorCount + d]</c>), and (when <see cref="IProblem{TGenome}.HasConstraints"/>)
    /// total constraint violations of individuals [<paramref name="start"/>, <paramref name="end"/>).
    /// </summary>
    void Evaluate(PopulationStorage population, Span<double> scores, Span<double> descriptors, Span<double> violations, int start, int end);
}
