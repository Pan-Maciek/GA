namespace GA;

/// <summary>
/// The sizes of a genome with genes sized at run time (<c>[Gene(Length = Gene.Runtime)]</c>). The generator derives a sealed
/// <c>Shape</c> class from it, nested in the genome, whose constructor takes every runtime length and works out the record
/// layout once. It is immutable: one engine uses one shape for its whole run.
/// </summary>
public abstract class GenomeShape
{
    /// <summary>For generated shapes, which call <see cref="Initialize"/> at the end of their constructor.</summary>
    protected GenomeShape() { }

    /// <summary>Size in bytes of one individual's record, a multiple of 8.</summary>
    public int RecordSize { get; private set; }

    /// <summary>Independently mutable units with these lengths: see <see cref="IGenome{TSelf}.GeneCount"/>.</summary>
    public int GeneCount { get; private set; }

    /// <summary>Identifies the layout with these lengths, for checkpoints: see <see cref="IGenome{TSelf}.LayoutHash"/>.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public ulong LayoutHash { get; private set; }

    /// <summary>GA parameters derived from the genome's complexity with these lengths: see <see cref="IGenome{TSelf}.RecommendedOptions"/>.</summary>
    public GaOptions RecommendedOptions { get; private set; } = null!;

    /// <summary>Sets what the engine reads; called once by the generated constructor.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected void Initialize(long recordBytes, long units, ulong layoutHash, GaOptions recommendedOptions)
    {
        // The record must stay addressable with an int, with room to spare for the population (as for fixed genomes).
        if (recordBytes > int.MaxValue / 2)
            throw new ArgumentOutOfRangeException(nameof(recordBytes), recordBytes, "These lengths make one record larger than 1 GiB.");
        RecordSize = (int)((recordBytes + 7) & ~7L);
        GeneCount = (int)Math.Min(int.MaxValue, units);
        LayoutHash = layoutHash;
        RecommendedOptions = recommendedOptions;
    }

    /// <summary>Throws unless <paramref name="length"/> is in [<paramref name="min"/>, 1073741823].</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected static int CheckLength(int length, int min, string parameter)
    {
        if (length < min || length > int.MaxValue / 2)
            throw new ArgumentOutOfRangeException(parameter, length, $"Must be between {min} and {int.MaxValue / 2}.");
        return length;
    }

    /// <summary>
    /// The recommended options of a genome: the same rules as the generated <c>RecommendedOptions</c> of genomes without
    /// runtime lengths, whose remarks explain each value.
    /// </summary>
    /// <param name="variables">D, the decision variables.</param>
    /// <param name="units">U, the mutable units.</param>
    /// <param name="blendScalars">B, the real scalars bred by BLX.</param>
    /// <param name="wholeGenes">The genome has permutation or sequence-mutated genes: the rate is capped at 0.2.</param>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static GaOptions Recommend(long variables, long units, long blendScalars, bool wholeGenes)
    {
        // Keep in step with GA.Generators/OptionsHeuristic.cs (Derive).
        const int minPopulation = 50, maxPopulation = 200, tournament = 5, minGenerations = 200, maxGenerations = 5000;
        const double maxWholeGeneRate = 0.2;
        long d = Math.Max(1, variables);
        int population = (int)Math.Clamp(RoundUp(10 * d, 10), minPopulation, maxPopulation);
        double rate = 1.0 / Math.Max(1, units + blendScalars);
        if (wholeGenes && rate > maxWholeGeneRate) rate = maxWholeGeneRate;
        return new GaOptions
        {
            PopulationSize = population,
            EliteCount = Math.Max(1, population / 100),
            Selection = Selection.Tournament(tournament),
            MutationRate = Rate.Fixed((float)rate),
            CrossoverRate = 0.9f,
            MaxGenerations = (int)Math.Clamp(RoundUp(50 * d, 100), minGenerations, maxGenerations),
        };

        static long RoundUp(long value, long step) => (value + step - 1) / step * step;
    }
}
