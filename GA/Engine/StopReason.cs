namespace GA;

/// <summary>Why a <c>Run</c> of <see cref="GeneticAlgorithm{TGenome}"/> ended.</summary>
public enum StopReason
{
    /// <summary>The stop condition returned true.</summary>
    Condition,
    /// <summary>The cancellation token was cancelled.</summary>
    Canceled,
    /// <summary><see cref="GaOptions.MaxDuration"/> was used up.</summary>
    MaxDuration,
    /// <summary>The requested number of generations was run.</summary>
    MaxGenerations,
}
