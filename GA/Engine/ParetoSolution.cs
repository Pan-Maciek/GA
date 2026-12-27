namespace GA;

/// <summary>
/// An individual copied out of <see cref="Nsga2{TGenome}"/> by <see cref="Nsga2{TGenome}.Snapshot"/> or
/// <see cref="Nsga2{TGenome}.SnapshotParetoFront"/>. It owns its genes and objective vector, so it never changes afterwards.
/// </summary>
public sealed class ParetoSolution<TGenome>
    where TGenome : IGenome<TGenome>, allows ref struct
{
    private readonly byte[] _record;
    private readonly GenomeShape? _shape;
    private readonly double[] _objectives;

    internal ParetoSolution(byte[] record, GenomeShape? shape, double[] objectives, double violation, int rank, double crowdingDistance)
    {
        _record = record;
        _shape = shape;
        _objectives = objectives;
        Violation = violation;
        Rank = rank;
        CrowdingDistance = crowdingDistance;
    }

    /// <summary>View of the genes. Writing through it changes this solution only.</summary>
    public TGenome Genome => TGenome.Create(ref MemoryMarshal.GetArrayDataReference(_record), _shape);

    /// <summary>Objective values in declaration order, as returned by the [Evaluate] method (before any negation for Minimize).</summary>
    public ReadOnlySpan<double> Objectives => _objectives;

    /// <summary>Total constraint violation; 0 when feasible (or there are no constraints).</summary>
    public double Violation { get; }

    /// <summary>Whether every constraint is satisfied.</summary>
    public bool IsFeasible => Violation == 0;

    /// <summary>Non-domination front index (0 = Pareto front).</summary>
    public int Rank { get; }

    /// <summary>Crowding distance within <see cref="Rank"/> (+∞ for boundary points).</summary>
    public double CrowdingDistance { get; }
}
