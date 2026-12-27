namespace GA.Tests;

public class PermutationGeneratorTests
{
    private static string Genome(string members) => $"public enum E {{ A, B, C }} public struct Op {{ }} [Genome] public ref partial struct G {{ {members} }}";

    public static TheoryData<string, string> InvalidSources => new()
    {
        // GA044: shape, length, and what it cannot be combined with
        { "GA044", Genome("[Permutation, Gene] public partial Span<int> X { get; }") },
        { "GA044", Genome("[Permutation, Gene(Length = 0)] public partial Span<int> X { get; }") },
        { "GA044", Genome("[Permutation, Gene(Length = -4)] public partial Span<int> X { get; }") },
        { "GA044", Genome("[Permutation, Gene(Length = 3)] public partial Span<float> X { get; }") },
        { "GA044", Genome("[Permutation, Gene(Length = 3)] public partial ref int X { get; }") },
        { "GA044", Genome("[Permutation, Gene(Length = 3)] public partial int X { get; set; }") },
        { "GA044", Genome("[Permutation, Gene(Length = 3)] public partial Span<int> X { get; set; }") },
        { "GA044", Genome("[Permutation] public partial Span<int> X { get; }") },
        { "GA044", Genome("[Permutation, Gene(Length = 3), Binary] public partial Span<int> X { get; }") },
        { "GA044", Genome("[Permutation, Gene(Length = 3), Domain(0, 2)] public partial Span<int> X { get; }") },
        { "GA004", Genome("[Permutation, Gene(Length = 3)] public Span<int> X => default;") },
        { "GA042", Genome("[Permutation, Gene(Length = 3, MutationRateFactor = -1)] public partial Span<int> X { get; }") },
        { "GA011", Genome("[Permutation, Gene(Length = 3), SwapMutation, GaussianMutation] public partial Span<int> X { get; }") },
        { "GA006", Genome("[Permutation, Gene(Length = 3), SwapMutation(Weight = 0), InversionMutation] public partial Span<int> X { get; }") },
        { "GA006", Genome("[Permutation, Gene(Length = 3), SwapMutation, InversionMutation(Weight = double.NaN)] public partial Span<int> X { get; }") },
        { "GA006", Genome("[Permutation, Gene(Length = 3), SwapMutation(Weight = double.PositiveInfinity)] public partial Span<int> X { get; }") },
        { "GA011", Genome("[Permutation, Gene(Length = 3), OrderCrossover, CycleCrossover] public partial Span<int> X { get; }") },

        // GA012: the other operators do not apply to permutation genes
        { "GA012", Genome("[Permutation, Gene(Length = 3), GaussianMutation] public partial Span<int> X { get; }") },
        { "GA012", Genome("[Permutation, Gene(Length = 3), RandomResetMutation] public partial Span<int> X { get; }") },
        { "GA012", Genome("[Permutation, Gene(Length = 3), CreepMutation] public partial Span<int> X { get; }") },
        { "GA012", Genome("[Permutation, Gene(Length = 3), Mutation<Op>] public partial Span<int> X { get; }") },
        { "GA012", Genome("[Permutation, Gene(Length = 3), UniformCrossover] public partial Span<int> X { get; }") },
        { "GA012", Genome("[Permutation, Gene(Length = 3), SinglePointCrossover] public partial Span<int> X { get; }") },
        { "GA012", Genome("[Permutation, Gene(Length = 3), TwoPointCrossover] public partial Span<int> X { get; }") },
        { "GA012", Genome("[Permutation, Gene(Length = 3), ArithmeticCrossover] public partial Span<int> X { get; }") },
        { "GA012", Genome("[Permutation, Gene(Length = 3), BlendCrossover] public partial Span<int> X { get; }") },
        { "GA012", Genome("[Permutation, Gene(Length = 3), SbxCrossover] public partial Span<int> X { get; }") },
        { "GA012", Genome("[Permutation, Gene(Length = 3), Crossover<Op>] public partial Span<int> X { get; }") },

        // GA012: OX / PMX / CX only apply to permutation genes
        { "GA012", Genome("[Gene(Length = 3), OrderCrossover] public partial Span<float> X { get; }") },
        { "GA012", Genome("[Gene(Length = 3), Domain(0, 5), PartiallyMappedCrossover] public partial Span<int> X { get; }") },
        { "GA012", Genome("[Gene, CycleCrossover] public partial ref float X { get; }") },
        { "GA012", Genome("[Binary, Gene, OrderCrossover] public partial float X { get; set; }") },
        { "GA012", Genome("[Gene, CycleCrossover] public partial E X { get; set; }") },
        { "GA012", Genome("[Gene(Length = 3), PositionBasedCrossover] public partial Span<float> X { get; }") },
        { "GA012", Genome("[Gene(Length = 3), AlternatingPositionCrossover] public partial Span<float> X { get; }") },
        { "GA012", Genome("[Gene(Length = 3), EdgeRecombinationCrossover] public partial Span<float> X { get; }") },
        { "GA012", Genome("[Gene, DisplacementMutation] public partial ref float X { get; }") },
        { "GA012", Genome("[Gene, OrOptMutation] public partial ref float X { get; }") },
        { "GA012", Genome("[Permutation, Gene(Length = 3), PolynomialMutation] public partial Span<int> X { get; }") },
        { "GA012", Genome("[Gene(Length = 3), Domain(0, 5), PolynomialMutation] public partial Span<int> X { get; }") },
        { "GA006", Genome("[Gene, PolynomialMutation(-1)] public partial ref float X { get; }") },

        // GA012: sequence mutations need a Span gene of real or integer kind
        { "GA012", Genome("[Gene, InversionMutation] public partial ref float X { get; }") },
        { "GA012", Genome("[Gene, Domain(0, 5), SwapMutation] public partial ref int X { get; }") },
        { "GA012", Genome("[Gene, InsertionMutation] public partial float X { get; set; }") },
        { "GA012", Genome("[Gene, Domain(0, 5), ScrambleMutation] public partial int X { get; set; }") },
        { "GA012", Genome("[Binary, Gene, InversionMutation] public partial float X { get; set; }") },
        { "GA012", Genome("[Binary, Gene, Domain(0, 5), SwapMutation] public partial int X { get; set; }") },
        { "GA012", Genome("[Gene, InsertionMutation] public partial E X { get; set; }") },
        { "GA012", Genome("[Gene, ScrambleMutation] public partial E X { get; set; }") },
        { "GA011", Genome("[Gene(Length = 3), SwapMutation, GaussianMutation] public partial Span<float> X { get; }") },
        { "GA011", Genome("[Gene(Length = 3), GaussianMutation, SwapMutation] public partial Span<float> X { get; }") },
        { "GA012", Genome("[Gene, SwapMutation, InversionMutation] public partial ref float X { get; }") },
    };

    [Theory]
    [MemberData(nameof(InvalidSources))]
    public void Reports_diagnostic(string id, string source)
    {
        var result = GeneratorTests.Run(source);
        Assert.Contains(result.GeneratorDiagnostics, d => d.Id == id);
    }

    [Theory]
    [InlineData("[Permutation, Gene] public partial Span<int> X { get; }")]
    [InlineData("[Permutation] public partial Span<int> X { get; }")]
    [InlineData("[Permutation, Gene(Length = 3)] public partial Span<float> X { get; }")]
    [InlineData("[Permutation, Gene(Length = 3), Domain(0, 2)] public partial Span<int> X { get; }")]
    [InlineData("[Permutation, Gene(Length = 3), GaussianMutation] public partial Span<int> X { get; }")]
    [InlineData("[Gene, InversionMutation] public partial ref float X { get; }")]
    public void Invalid_permutation_genes_do_not_cause_cascading_compiler_errors(string member)
    {
        var result = GeneratorTests.Run(Genome(member));
        Assert.NotEmpty(result.GeneratorDiagnostics);
        Assert.DoesNotContain(result.GeneratorDiagnostics, d => d.Id == "GA019");
        Assert.Empty(result.CompilationErrors);
    }

    [Fact]
    public void Valid_operator_combinations_compile_cleanly()
    {
        var result = GeneratorTests.Run("""
            public record struct Pt(float X, float Y);
            [Genome]
            public readonly ref partial struct G
            {
                [Permutation, Gene(Length = 5)] public partial Span<int> A { get; }
                [Permutation, Gene(Length = 5), PartiallyMappedCrossover, SwapMutation] public partial Span<int> B { get; }
                [Permutation, Gene(Length = 5, MutationRateFactor = 2.5), CycleCrossover, InsertionMutation] public partial Span<int> C { get; }
                [Permutation, Gene(Length = 1), OrderCrossover, ScrambleMutation] public partial Span<int> D { get; }
                [Gene(Length = 5), Domain(-1, 1), InversionMutation] public partial Span<float> E { get; }
                [Gene(Length = 5), Domain(0, 9), SwapMutation, UniformCrossover] public partial Span<int> F { get; }
                [Gene(Length = 5), Domain(-1, 1), InsertionMutation, SbxCrossover] public partial Span<Pt> H { get; }
                [Gene(Length = 5), Domain(-1, 1), ScrambleMutation, SinglePointCrossover(PerScalar = true)] public partial Span<double> I { get; }
            }
            """);
        Assert.Empty(result.GeneratorDiagnostics);
        Assert.Empty(result.CompilationErrors);
        string g = result.Sources.Single();
        Assert.Contains("global::GA.PermutationOperators.Randomize(genome.__Span<int>(40, 5), ref rng);", g);
        Assert.Contains("global::GA.PermutationOperators.OrderCrossover(", g);
        Assert.Contains("global::GA.PermutationOperators.PartiallyMappedCrossover(", g);
        Assert.Contains("global::GA.PermutationOperators.CycleCrossover(", g);
        Assert.Contains("global::GA.SequenceOperators.Inversion<int>(genome.__Span<int>(40, 5), rate, ref rng);", g);
        Assert.Contains("global::GA.SequenceOperators.Swap<int>(", g);
        Assert.Contains("global::GA.SequenceOperators.Insertion<int>(", g);
        Assert.Contains("global::GA.SequenceOperators.Scramble<int>(", g);
        Assert.Contains("global::GA.SequenceOperators.Inversion<float>(", g);
        Assert.Contains("global::GA.SequenceOperators.Insertion<global::Pt>(genome.__Span<global::Pt>(144, 5), ", g);
        Assert.Contains("global::GA.SequenceOperators.Scramble<double>(", g);
    }

    [Fact]
    public void Newer_operators_compile_to_their_calls()
    {
        var result = GeneratorTests.Run("""
            public record struct Pt(float X, float Y);
            [Genome]
            public readonly ref partial struct G
            {
                [Permutation, Gene(Length = 5), PositionBasedCrossover, DisplacementMutation] public partial Span<int> A { get; }
                [Permutation, Gene(Length = 5), AlternatingPositionCrossover, OrOptMutation] public partial Span<int> B { get; }
                [Permutation, Gene(Length = 5), EdgeRecombinationCrossover] public partial Span<int> C { get; }
                [Gene(Length = 5), Domain(-1, 1), DisplacementMutation] public partial Span<Pt> D { get; }
                [Gene(Length = 5), Domain(-1, 1), PolynomialMutation, SbxCrossover] public partial Span<double> E { get; }
                [Gene(Length = 50), Domain(-1, 1), PolynomialMutation(5)] public partial Span<float> F { get; }
            }
            """);
        Assert.Empty(result.GeneratorDiagnostics);
        Assert.Empty(result.CompilationErrors);
        string g = result.Sources.Single();
        Assert.Contains("global::GA.PermutationOperators.PositionBasedCrossover(", g);
        Assert.Contains("global::GA.PermutationOperators.AlternatingPositionCrossover(", g);
        Assert.Contains("global::GA.PermutationOperators.EdgeRecombinationCrossover(", g);
        Assert.Contains("global::GA.SequenceOperators.Displacement<int>(", g);
        Assert.Contains("global::GA.SequenceOperators.OrOpt<int>(", g);
        Assert.Contains("global::GA.SequenceOperators.Displacement<global::Pt>(", g);
        Assert.Contains("global::GA.RealOperators.PolynomialSingle<double>(", g); // E and F share one skip
        Assert.Contains("global::GA.RealOperators.PolynomialSingle<float>(", g); // E and F share one skip
    }

    [Fact]
    public void Several_sequence_mutations_become_branches_by_weight()
    {
        var result = GeneratorTests.Run("""
            [Genome]
            public readonly ref partial struct G
            {
                [Permutation, Gene(Length = 5), InversionMutation, OrOptMutation(Weight = 2), SwapMutation] public partial Span<int> A { get; }
                [Gene(Length = 5, MutationRateFactor = 0.5), Domain(-1, 1), InsertionMutation(Weight = 1e308), DisplacementMutation(Weight = 1e308)] public partial Span<float> B { get; }
                [Permutation, Gene(Length = 5), SwapMutation(Weight = 3)] public partial Span<int> C { get; }
            }
            """);
        Assert.Empty(result.GeneratorDiagnostics);
        Assert.Empty(result.CompilationErrors);
        string g = System.Text.RegularExpressions.Regex.Replace(result.Sources.Single(), @"\s+", " "); // the layout does not matter here
        Assert.Matches(@"if \(rng\.NextDouble\(\) < rate\) \{ ulong pick = rng\.NextUInt64\(\) >> 11; if \(pick < 2251799813685248UL\) global::GA\.SequenceOperators\.Inversion<int>\([^;]*, ref rng\); else if \(pick < 6755399441055744UL\) global::GA\.SequenceOperators\.OrOpt<int>\([^;]*, ref rng\); else global::GA\.SequenceOperators\.Swap<int>\([^;]*, ref rng\); \}", g);
        Assert.Matches(@"if \(pick < 4503599627370496UL\) global::GA\.SequenceOperators\.Insertion<float>", g);
        Assert.Contains("one of: inversion (25%), Or-opt (50%), swap (25%)", g);
        Assert.Matches(@"SequenceOperators\.Swap<int>\([^;]*, rate, ref rng\);", g); // a single mutation is called as before
        Assert.Contains("U = 3 mutable units", g);
    }

    [Fact]
    public void Complexity_is_n_variables_and_one_unit_in_the_generated_docs()
    {
        var result = GeneratorTests.Run("""
            public record struct Pt(float X, float Y);
            [Genome]
            public readonly ref partial struct G
            {
                [Permutation, Gene(Length = 10)] public partial Span<int> Order { get; }
                [Gene, Domain(-1, 1)] public partial ref float Single { get; }
                [Gene(Length = 5), Domain(-1, 1)] public partial Span<float> Plain { get; }
                [Gene(Length = 3), Domain(-1, 1), InversionMutation] public partial Span<Pt> Points { get; }
                [Gene(Length = 4), Domain(0, 9), ScrambleMutation] public partial Span<int> Ints { get; }
            }
            """);
        Assert.Empty(result.GeneratorDiagnostics);
        Assert.Empty(result.CompilationErrors);
        string g = result.Sources.Single();
        // D = 10 + 1 + 5 + 6 + 4, U = 1 + 1 + 5 + 1 + 1
        Assert.Contains("D = 26 decision variables (12 real, 4 integer, 0 enum, 0 binary, 10 permutation items)", g);
        Assert.Contains("U = 9 mutable units (6 scalars + 0 enums + 0 bits + 1 permutations + 2 sequences)", g);
        Assert.Contains("/// PopulationSize  200 = 10 × D = 260, rounded up to a multiple of 10, clamped to [50, 200]", g);
        Assert.Contains("mutation rate 1/15", g); // 1 / (U + B): the 6 BLX scalars of Single and Plain count twice
        Assert.Contains("1 / (U + B) with B = 6 real scalars bred by BLX: BLX moves values itself, so they get half the mutations", g);
        Assert.Contains("public static int GeneCount => 9;", g);
        Assert.Contains("Span<int>, permutation of 0..9 (D = 10, U = 1)", g);                 // layout table
        Assert.Contains("Span<global::Pt>, 3 × Pt (2 floats each) (U = 1)", g.Replace("Span<Pt>", "Span<global::Pt>"));
        Assert.Contains("10 decision variables, 1 mutable unit", g);
        Assert.Contains("only rearranges existing values: new values come from crossover and initialisation", g);
        Assert.Contains("// Order: bytes [0, 40), random permutation of 0..9 (Fisher-Yates).", g);
        Assert.Contains("// Order: bytes [0, 40), inversion.", g);
        Assert.Contains("// Order: bytes [0, 40), order (OX1).", g);
    }

    [Fact]
    public void Genomes_without_these_genes_keep_their_text()
    {
        var result = GeneratorTests.Run("""
            [Genome] public readonly ref partial struct G
            {
                [Gene(Length = 8), Domain(-1, 1)] public partial Span<float> S { get; }
                [Gene, Domain(0, 9)] public partial ref int N { get; }
            }
            """);
        string g = result.Sources.Single();
        Assert.Contains("D = 9 decision variables (8 real, 1 integer, 0 enum, 0 binary)", g);
        Assert.Contains("U = 9 mutable units (9 scalars + 0 enums + 0 bits)", g);
        Assert.Contains("/// <summary>Independently mutable units: scalars, bits of binary genes, and one per enum gene.</summary>", g);
        Assert.DoesNotContain("permutation", g);
        Assert.DoesNotContain("sequence", g);
    }

    [Fact]
    public void Rate_factor_applies_to_permutation_and_sequence_genes()
    {
        var result = GeneratorTests.Run("""
            [Genome]
            public readonly ref partial struct G
            {
                [Permutation, Gene(Length = 9, MutationRateFactor = 0.5)] public partial Span<int> P { get; }
                [Gene(Length = 20, MutationRateFactor = 0.5), Domain(-1, 1), SwapMutation] public partial Span<float> S { get; }
                [Permutation, Gene(Length = 9, MutationRateFactor = 0)] public partial Span<int> Frozen { get; }
                [Gene(Length = 20), Domain(-1, 1)] public partial Span<float> Plain { get; }
            }
            """);
        Assert.Empty(result.GeneratorDiagnostics);
        Assert.Empty(result.CompilationErrors);
        string g = result.Sources.Single();
        Assert.Contains("// P: bytes [0, 36), inversion, rate × 0.5.", g);
        Assert.Contains("global::GA.SequenceOperators.Inversion<int>(genome.__Span<int>(0, 9), rate1, ref rng);", g);
        Assert.Contains("global::GA.SequenceOperators.Swap<float>(genome.__Span<float>(36, 20), rate1, ref rng);", g);
        Assert.Contains("// Frozen: bytes [116, 152), inversion, never mutated (MutationRateFactor = 0).", g);
        Assert.Contains("MutationRateFactor = 0.5: effective rate = min(1, mutation rate × 0.5)", g);
        Assert.DoesNotContain("skip1", g); // the sequence genes take rates; only Plain (20 scalars) uses the geometric skip
    }
}
