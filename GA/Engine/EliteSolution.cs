namespace GA;

/// <summary>
/// An elite copied out of <see cref="MapElites{TGenome}"/> by <see cref="MapElites{TGenome}.SnapshotCell"/>,
/// <see cref="MapElites{TGenome}.SnapshotBest"/>, or <see cref="MapElites{TGenome}.SnapshotArchive"/>. It owns its
/// genes and descriptor vector, so it never changes afterwards.
/// </summary>
public sealed class EliteSolution<TGenome>
    where TGenome : IGenome<TGenome>, allows ref struct
{
    private readonly byte[] _record;
    private readonly GenomeShape? _shape;
    private readonly double[] _descriptors;

    internal EliteSolution(byte[] record, GenomeShape? shape, double fitness, double violation, int cellIndex, double[] descriptors)
    {
        _record = record;
        _shape = shape;
        Fitness = fitness;
        Violation = violation;
        CellIndex = cellIndex;
        _descriptors = descriptors;
    }

    /// <summary>View of the genes. Writing through it changes this solution only.</summary>
    public TGenome Genome => TGenome.Create(ref MemoryMarshal.GetArrayDataReference(_record), _shape);

    /// <summary>Fitness as returned by the [Evaluate] method (before any negation for Minimize).</summary>
    public double Fitness { get; }

    /// <summary>Total constraint violation; 0 when feasible (or there are no constraints).</summary>
    public double Violation { get; }

    /// <summary>Whether every constraint is satisfied.</summary>
    public bool IsFeasible => Violation == 0;

    /// <summary>Flat index of the archive cell this elite occupies.</summary>
    public int CellIndex { get; }

    /// <summary>Exact continuous behavioral descriptors of this elite, in declaration order.</summary>
    public ReadOnlySpan<double> Descriptors => _descriptors;
}
