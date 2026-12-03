using System;
using System.Collections.Generic;
using System.Linq;

namespace GA.Generators;

/// <summary>
/// Derives GA parameters from a genome's complexity at compile time. The values and the reasoning
/// behind each one are emitted into the generated <c>RecommendedOptions</c> remarks.
/// </summary>
/// <remarks>
/// D = decision variables: every real/integer scalar counts once (a <c>Point(X, Y)</c> is 2), and a
/// binary or enum gene counts once however many bits encode it. Every flag of a bool gene or <c>BitSet</c> counts once.
/// U = mutable units: scalars, enum genes and the bits of binary genes, i.e. what the mutation rate applies to.
/// A permutation gene is n decision variables (its items) but exactly one mutable unit, and so is a real or integer
/// <c>Span</c> gene with a sequence mutation: it is mutated at most once as a whole.
/// </remarks>
internal sealed record OptionsHeuristic(
    int RealScalars, int IntegerScalars, int EnumGenes, int BinaryGenes, int Bits,
    int PermutationItems, int PermutationGenes, int SequenceGenes, int SequenceScalars,
    int PopulationSize, int EliteCount, int TournamentSize, double MutationRate, double CrossoverRate, int MaxGenerations)
{
    /// <summary>
    /// Bounds of the default population. With <c>GA.Benchmarks -- quality population</c>, 200 beats the old cap of 1000 (500 on
    /// 50 real variables) on nearly every seed up to 100,000 evaluations and is about level at 1 million; only the
    /// knapsacks end slightly worse there.
    /// </summary>
    public const int MinPopulation = 50, MaxPopulation = 200;

    /// <summary>
    /// Default tournament size at every population. With <c>GA.Benchmarks -- quality tournament</c>, 5 beats the old 2 and 3 by far
    /// on most real functions and on the larger knapsack, and is faster on tours at short budgets and about level at long ones. 7 and 10 are
    /// better still on smooth functions (7 most), but worse on Rosenbrock with 50 variables and mostly on the knapsacks at long budgets.
    /// Quadratic assignment with inversion and CX prefers 3.
    /// </summary>
    public const int DefaultTournament = 5;

    public const int MinGenerations = 200, MaxGenerationsCap = 5000;

    /// <summary>
    /// Highest default mutation rate of a genome with genes that are mutated as a whole (permutations, sequence mutations).
    /// 1 / U would rearrange nearly every child of a genome with one such gene, so good orders are lost again. Measured on
    /// TSPs of 30-200 cities and a swap-mutated Span: 0.2 is clearly better than 1 (by 60% at 200 cities) and
    /// close to the best rate everywhere; a quadratic assignment problem is indifferent (0.4% worse).
    /// </summary>
    public const double MaxWholeGeneRate = 0.2;

    private bool IsRateCapped => PermutationGenes + SequenceGenes > 0 && 1.0 / Math.Max(1, Units) > MaxWholeGeneRate;

    /// <summary>The default mutation rate for generated docs: <c>1 / U</c> with the number, or the cap.</summary>
    public string RateText => IsRateCapped ? Text.Number(MaxWholeGeneRate) : $"1 / {Units}";

    // SequenceScalars are real/integer scalars of genes mutated as a whole: decision variables, but one unit per gene.
    public int Variables => RealScalars + IntegerScalars + EnumGenes + BinaryGenes + PermutationItems;
    public int Units => RealScalars + IntegerScalars - SequenceScalars + EnumGenes + Bits + PermutationGenes + SequenceGenes;

    /// <summary>
    /// The counts of a genome with nested genomes: its own genes plus every child's counts times the child's length.
    /// The child's counts come from the same function applied to the child's model, so the two cannot disagree.
    /// </summary>
    public static OptionsHeuristic Compute(IEnumerable<GeneModel> genes, IEnumerable<NestedModel> nested)
    {
        var own = Counts(genes);
        foreach (var n in nested)
            own = own.Plus(n.Child, n.Length);
        return Derive(own);
    }

    public static OptionsHeuristic Compute(IEnumerable<GeneModel> genes) => Derive(Counts(genes));

    /// <summary>This genome's counts plus <paramref name="times"/> times <paramref name="other"/>'s.</summary>
    private OptionsHeuristic Plus(OptionsHeuristic other, int times) => this with
    {
        RealScalars = RealScalars + other.RealScalars * times,
        IntegerScalars = IntegerScalars + other.IntegerScalars * times,
        EnumGenes = EnumGenes + other.EnumGenes * times,
        BinaryGenes = BinaryGenes + other.BinaryGenes * times,
        Bits = Bits + other.Bits * times,
        PermutationItems = PermutationItems + other.PermutationItems * times,
        PermutationGenes = PermutationGenes + other.PermutationGenes * times,
        SequenceGenes = SequenceGenes + other.SequenceGenes * times,
        SequenceScalars = SequenceScalars + other.SequenceScalars * times,
    };

    private static OptionsHeuristic Counts(IEnumerable<GeneModel> genes)
    {
        int real = 0, integer = 0, enums = 0, binary = 0, bits = 0, permutationItems = 0, permutations = 0, sequences = 0, sequenceScalars = 0;
        foreach (var g in genes)
        {
            switch (g.Kind)
            {
                case GeneKind.Enum: enums++; break; // one decision variable and one mutable unit, whatever its bit count
                case GeneKind.EnumSpan: enums += g.Count; break; // every item is a variable and a unit
                case GeneKind.Binary: binary++; bits += g.Count; break;
                case GeneKind.Bool: binary += g.Count; bits += g.Count; break; // every flag is a variable and a unit
                case GeneKind.Permutation: permutations++; permutationItems += g.Count; break; // n variables, one unit
                case GeneKind.Integer: integer += g.Count; break;
                default: real += g.Count; break;
            }
            if (g.Kind is GeneKind.Real or GeneKind.Integer && g.IsSequenceMutated)
            {
                sequences++;
                sequenceScalars += g.Count;
            }
        }
        return new OptionsHeuristic(real, integer, enums, binary, bits, permutationItems, permutations, sequences, sequenceScalars, 0, 0, 0, 0, 0, 0);
    }

    /// <summary>Fills in the recommended options from the counts.</summary>
    private static OptionsHeuristic Derive(OptionsHeuristic counts)
    {
        int d = Math.Max(1, counts.Variables);
        int u = Math.Max(1, counts.Units);

        // Population grows linearly with dimensionality (the "10 x D" rule of thumb from DE/real-coded GAs).
        int population = Clamp(RoundUp(10 * d, 10), MinPopulation, MaxPopulation);
        // Keep the top 1%: enough to never lose the best, few enough not to stall diversity.
        int elite = Math.Max(1, population / 100);
        int tournament = DefaultTournament;
        // One mutated unit per child on average, but genes that are rearranged as a whole need unmutated children too.
        double mutation = counts.IsRateCapped ? MaxWholeGeneRate : 1.0 / u;
        // Budget grows with dimensionality as well.
        int generations = Clamp(RoundUp(50 * d, 100), MinGenerations, MaxGenerationsCap);

        return counts with
        {
            PopulationSize = population, EliteCount = elite, TournamentSize = tournament,
            MutationRate = mutation, CrossoverRate = 0.9, MaxGenerations = generations,
        };
    }

    /// <summary>Lines for the generated <c>&lt;code&gt;</c> block explaining every value.</summary>
    public IEnumerable<(string Key, string Value)> Explain()
    {
        // Genes of the newer kinds add a term only when present, so the text for other genomes is unchanged.
        string permutationItems = PermutationItems > 0 ? $", {PermutationItems} permutation items" : "";
        string permutations = PermutationGenes > 0 ? $" + {PermutationGenes} permutations" : "";
        string sequences = SequenceGenes > 0 ? $" + {SequenceGenes} sequences" : "";
        yield return ("Complexity", $"D = {Variables} decision variables ({RealScalars} real, {IntegerScalars} integer, {EnumGenes} enum, {BinaryGenes} binary{permutationItems})");
        yield return ("", $"U = {Units} mutable units ({RealScalars + IntegerScalars - SequenceScalars} scalars + {EnumGenes} enums + {Bits} bits{permutations}{sequences})");
        yield return ("PopulationSize", $"{PopulationSize} = 10 × D = {10 * Variables}, rounded up to a multiple of 10, clamped to [{MinPopulation}, {MaxPopulation}]");
        yield return ("EliteCount", $"{EliteCount} = 1% of the population, at least 1");
        yield return ("Selection", $"Tournament({TournamentSize}) = size {DefaultTournament} at every population");
        yield return ("MutationRate", IsRateCapped
            ? $"{Text.Number(MutationRate)} = 1 / U = {Text.Number(1.0 / Math.Max(1, Units))}, capped at {Text.Number(MaxWholeGeneRate)} because permutations and sequences are rearranged as a whole"
            : $"{Text.Number(MutationRate)} = 1 / U: one mutated unit per child on average");
        yield return ("CrossoverRate", $"{Text.Number(CrossoverRate)} = usual value for generational GAs");
        yield return ("MaxGenerations", $"{MaxGenerations} = 50 × D = {50 * Variables}, rounded up to a multiple of 100, clamped to [{MinGenerations}, {MaxGenerationsCap}]");
    }

    public string Summary =>
        $"population {PopulationSize}, {MaxGenerations} generations, mutation rate {(IsRateCapped ? Text.Number(MaxWholeGeneRate) : $"1/{Units}")}, elite {EliteCount}, tournament {TournamentSize}";

    private static int RoundUp(int value, int step) => (value + step - 1) / step * step;

    private static int Clamp(int value, int min, int max) => Math.Min(max, Math.Max(min, value));
}
