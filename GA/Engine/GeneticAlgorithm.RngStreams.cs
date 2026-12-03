namespace GA;

public partial class GeneticAlgorithm<TGenome>
{
    /// <summary>Rng stream for repairing generation <paramref name="generation"/>; disjoint from the breeding streams (0, 1, ...) and initialisation (ulong.MaxValue).</summary>
    private static ulong RepairStream(int generation) => ulong.MaxValue - 1 - (ulong)generation;

    /// <summary>Rng stream for <c>[Initialize]</c>: 2^63 is above the breeding streams (generations, below 2^31) and below the repair streams (ulong.MaxValue - 1 - generation) and initialisation (ulong.MaxValue).</summary>
    private const ulong InitializeStream = 1UL << 63;

    /// <summary>Rng stream for randomizing the initial population, also by <c>[Random]</c> methods.</summary>
    private const ulong RandomizeStream = ulong.MaxValue;

    /// <summary>Rng stream for mutating duplicates, and the one after it for repairing them: from 2^62 up, clear of all other streams.</summary>
    private static ulong DuplicateStream(int generation, int round) => (1UL << 62) + (ulong)generation * (2 * DuplicateRounds) + (ulong)round * 2;

    /// <summary>Rng stream for repairing injected genomes: from 2^61 up, clear of all other streams.</summary>
    private static ulong InjectStream(int generation) => (1UL << 61) + (ulong)generation;
}
