namespace GA;

/// <summary>
/// A genome that declares its own <see cref="FitnessAttribute"/> method: a shortcut for problems
/// that need no data. The generator wraps that method in <see cref="DefaultProblem"/>.
/// </summary>
public interface ISelfEvaluatingGenome<TSelf> : IGenome<TSelf>
    where TSelf : ISelfEvaluatingGenome<TSelf>, allows ref struct
{
    static abstract IProblem<TSelf> DefaultProblem { get; }
}
