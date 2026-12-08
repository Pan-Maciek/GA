namespace GA;

/// <summary>
/// An individual copied out of an engine by <see cref="GeneticAlgorithm{TGenome}.SnapshotBest"/>. It owns its genes, so
/// it never changes afterwards, whatever the engine does.
/// </summary>
public sealed class Solution<TGenome>
    where TGenome : IGenome<TGenome>, allows ref struct
{
    private readonly byte[] _record; // one record on the regular GC heap (avoids POH fragmentation)
    private readonly GenomeShape? _shape;

    internal Solution(byte[] record, GenomeShape? shape, double fitness, double violation)
    {
        _record = record;
        _shape = shape;
        Fitness = fitness;
        Violation = violation;
    }

    /// <summary>View of the genes. Writing through it changes this solution only.</summary>
    public TGenome Genome => TGenome.IsSized
        ? TGenome.Create(ref MemoryMarshal.GetArrayDataReference(_record), _shape)
        : TGenome.Create(ref MemoryMarshal.GetArrayDataReference(_record));

    /// <summary>Fitness as returned by the [Fitness] method.</summary>
    public double Fitness { get; }

    /// <summary>Total constraint violation; 0 when feasible (or there are no constraints).</summary>
    public double Violation { get; }

    /// <summary>Whether every constraint is satisfied.</summary>
    public bool IsFeasible => Violation == 0;
}
