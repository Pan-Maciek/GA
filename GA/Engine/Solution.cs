namespace GA;

/// <summary>
/// An individual copied out of an engine by <see cref="GeneticAlgorithm{TGenome}.SnapshotBest"/>. It owns its genes, so
/// it never changes afterwards, whatever the engine does.
/// </summary>
public sealed class Solution<TGenome>
    where TGenome : IGenome<TGenome>, allows ref struct
{
    private readonly PopulationStorage _storage; // one record

    internal Solution(PopulationStorage storage, double fitness, double violation)
    {
        _storage = storage;
        Fitness = fitness;
        Violation = violation;
    }

    /// <summary>View of the genes. Writing through it changes this solution only.</summary>
    public TGenome Genome => _storage.View<TGenome>(0);

    /// <summary>Fitness as returned by the [Fitness] method.</summary>
    public double Fitness { get; }

    /// <summary>Total constraint violation; 0 when feasible (or there are no constraints).</summary>
    public double Violation { get; }

    /// <summary>Whether every constraint is satisfied.</summary>
    public bool IsFeasible => Violation == 0;
}
