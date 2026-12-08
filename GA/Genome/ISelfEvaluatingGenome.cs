namespace GA;

/// <summary>
/// A genome that declares its own <see cref="FitnessAttribute"/> method: a shortcut for problems
/// that need no data. The generator wraps that method in <see cref="DefaultProblem"/>.
/// </summary>
public interface ISelfEvaluatingGenome<TSelf> : IGenome<TSelf>
    where TSelf : ISelfEvaluatingGenome<TSelf>, allows ref struct
{
    static abstract IProblem<TSelf> DefaultProblem { get; }

    /// <summary>
    /// For a genome with genes sized at run time: <see cref="DefaultProblem"/> with these sizes. Used by
    /// <c>GeneticAlgorithm.Create&lt;TGenome&gt;(shape)</c>; pass it to <c>GeneticAlgorithm.Resume</c> to continue such a run.
    /// </summary>
    static virtual IProblem<TSelf> CreateProblem(GenomeShape shape)
        => throw new NotSupportedException($"{typeof(TSelf).Name} has no genes sized at run time: use GeneticAlgorithm.Create<{typeof(TSelf).Name}>() without a shape.");
}
