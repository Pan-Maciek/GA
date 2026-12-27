using System.Collections.Immutable;
using GA.Generators;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace GA.Tests;

public class GeneratorTests
{
    private static readonly MetadataReference[] References =
        ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Select(p => MetadataReference.CreateFromFile(p))
            .Append(MetadataReference.CreateFromFile(typeof(GenomeAttribute).Assembly.Location))
            .ToArray();

    internal sealed record Result(
        ImmutableArray<Diagnostic> GeneratorDiagnostics,
        ImmutableArray<Diagnostic> CompilationErrors,
        ImmutableArray<Diagnostic> CompilationWarnings,
        string[] Sources);

    /// <summary>Runs the generator on <paramref name="sources"/> (one syntax tree each) and compiles the result.</summary>
    /// <remarks>Fails the test if the generator threw (reported by Roslyn as CS8785).</remarks>
    internal static Result Run(params string[] sources)
    {
        var parseOptions = new CSharpParseOptions(LanguageVersion.Preview);
        var compilation = CSharpCompilation.Create(
            "Test",
            sources.Select((s, i) => CSharpSyntaxTree.ParseText("using System; using GA;\n" + s, parseOptions, path: $"Source{i}.cs")),
            References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var driver = CSharpGeneratorDriver.Create([new GenomeGenerator().AsSourceGenerator()], parseOptions: parseOptions)
            .RunGeneratorsAndUpdateCompilation(compilation, out var output, out var generatorDiagnostics);
        var runResult = driver.GetRunResult();
        Assert.All(runResult.Results, r => Assert.Null(r.Exception));
        Assert.DoesNotContain(generatorDiagnostics, d => d.Id == "CS8785");

        var diagnostics = output.GetDiagnostics();
        var errors = diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToImmutableArray();
        var warnings = diagnostics.Where(d => d.Severity == DiagnosticSeverity.Warning).ToImmutableArray();
        var generated = runResult.GeneratedTrees.Select(t => t.ToString()).ToArray();
        return new Result(generatorDiagnostics, errors, warnings, generated);
    }

    /// <summary>The compilation of <paramref name="source"/> including the generated code.</summary>
    internal static Compilation Compile(string source)
    {
        var parseOptions = new CSharpParseOptions(LanguageVersion.Preview);
        var compilation = CSharpCompilation.Create("Test",
            [CSharpSyntaxTree.ParseText("using System; using GA;\n" + source, parseOptions, path: "Source.cs")],
            References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        CSharpGeneratorDriver.Create([new GenomeGenerator().AsSourceGenerator()], parseOptions: parseOptions)
            .RunGeneratorsAndUpdateCompilation(compilation, out var output, out _);
        return output;
    }

    private const string ValidSource = """
        namespace Demo;
        public record struct P(float X, float Y);

        [Genome]
        public readonly ref partial struct G
        {
            [Gene(Length = 4), Domain(-10, 10)] public partial Span<P> Points { get; }
            [Gene, Domain(0, 9)] public partial ref int N { get; }
            [Binary, Gene, Domain(0, 1)] public partial float R { get; set; }
        }

        public static class Outer2 { }

        public partial class Outer
        {
            [Problem]
            public sealed partial class Prob
            {
                [Fitness(Goal.Minimize)] public double Score(in G g) => g.N + g.R;
            }
        }
        """;

    [Fact]
    public void Valid_genome_and_nested_problem_compile_cleanly()
    {
        var result = Run(ValidSource);
        Assert.Empty(result.GeneratorDiagnostics);
        Assert.Empty(result.CompilationErrors);
        Assert.Equal(2, result.Sources.Length);
    }

    [Fact]
    public void Constraints_and_repair_compile_cleanly()
    {
        var result = Run("""
            [Genome] public readonly ref partial struct G { [Gene] public partial ref float X { get; } }
            [Genome] public readonly ref partial struct H { [Gene] public partial ref float X { get; } }
            [Problem] public sealed partial class P
            {
                [Fitness] public float F(G g) => g.X;
                [Fitness] public float F(H h) => h.X;
                [Constraint] public float C1(G g) => g.X - 0.5f;
                [Constraint] public double C2(in G g) => -g.X;
                [Constraint] public float C3(H h) => h.X;
                [Repair] public void R1(G g) { }
                [Repair] public void R2(ref readonly H h, ref Rng rng) { }
            }
            """);
        Assert.Empty(result.GeneratorDiagnostics);
        Assert.Empty(result.CompilationErrors);
        string problem = result.Sources.Single(s => s.Contains("partial class P"));
        Assert.Contains("subject to C1, C2 (Deb's feasibility rules)", problem);
        Assert.Contains("repaired by R1() before evaluation", problem);
        Assert.Contains("this.R2(in genome, ref rng);", problem);
    }

    [Fact]
    public void Genes_get_their_own_blocks_ordered_by_scalar_size()
    {
        var result = Run("""
            [Genome]
            public readonly ref partial struct G
            {
                [Gene(Length = 3), Domain(-1, 1)] public partial Span<float> A { get; }
                [Gene, Domain(0, 9)] public partial ref int B { get; }
                [Binary(Bits = 3), Gene] public partial float C { get; set; }
                [Gene(Length = 2), Domain(-1, 1)] public partial Span<float> D { get; }
                [Gene] public partial double E { get; set; }
            }
            """);
        Assert.Empty(result.GeneratorDiagnostics);
        Assert.Empty(result.CompilationErrors);
        string g = result.Sources.Single();
        Assert.Contains("3 bits in 1 ulong at byte 0, E at byte 8, A at byte 16, B at byte 28, D at byte 32; 40 bytes in all", g);
        Assert.Contains("this.__Span<float>(16, 3)", g);
        Assert.Contains("ref this.__Ref<int>(28)", g);
        Assert.Contains("this.__Span<float>(32, 2)", g);
        Assert.Contains("this.__Ref<double>(8) = value", g);
    }

    [Fact]
    public void Generated_code_is_documented()
    {
        var result = Run(ValidSource);
        string genome = result.Sources.Single(s => s.Contains("ref partial struct G"));
        string problem = result.Sources.Single(s => s.Contains("partial class Prob"));

        Assert.Contains("// Genome layout of G (one individual):", genome);
        Assert.Contains("/// Mutation   Gaussian: x += N(0, σ), σ = 0.1 × (max − min) = 2", genome);
        Assert.Contains("/// Encoding   16-bit fixed point, Gray-coded", genome);
        Assert.Contains("// Points: bytes [8, 40), BLX-α (α = 0.5).", genome);
        Assert.Contains("with Score(in G), minimized", problem);
        Assert.Contains("negated because the goal is Minimize", problem);
        Assert.Contains("/// PopulationSize  100 = 10 × D = 100", genome); // 8 (4 points) + 1 int + 1 binary
        Assert.Contains("CreateOptions() => global::Demo.G.RecommendedOptions;", problem);
    }

    [Fact]
    public void Contiguous_binary_genes_coalesce_into_single_bit_flip_and_mixed_genes_share_one_skip()
    {
        var runs = Run("""
            [Genome]
            public readonly ref partial struct G
            {
                [Binary(Bits = 12), Gene, Domain(0, 1)] public partial float B1 { get; set; }
                [Gene(MutationRateFactor = 2)] public partial float MiddleFloat { get; set; }
                [Binary(Bits = 20), Gene, Domain(0, 1)] public partial float B2 { get; set; }
            }
            """);
        Assert.Empty(runs.CompilationErrors);
        string onlyBits = runs.Sources.Single();
        // The genes of factor 1 are B1 [0, 12) and B2 [12, 32), contiguous in the bit block even with a float gene between
        // them: one Flip pass, not the shared skip.
        Assert.Contains("// B1, B2: bits [0, 32), bit flip.", onlyBits);
        Assert.Contains("global::GA.BitOperators.Flip(genome.__bits, 0, 32, skip, ref rng);", onlyBits);

        var result = Run("""
            public enum Mode { A, B, C }
            [Genome]
            public readonly ref partial struct G
            {
                [Binary(Bits = 12), Gene, Domain(0, 1)] public partial float B1 { get; set; }
                [Gene] public partial float MiddleFloat { get; set; }
                [Binary(Bits = 20), Gene, Domain(0, 1)] public partial float B2 { get; set; }
                [Gene] public partial Mode M { get; set; }
                [Binary(Bits = 10), Gene, Domain(0, 1)] public partial float B3 { get; set; }
            }
            """);
        Assert.Empty(result.GeneratorDiagnostics);
        Assert.Empty(result.CompilationErrors);
        string genome = result.Sources.Single();

        // All five genes mutate unit by unit with the same rate: one skip walks their 12 + 1 + 20 + 1 + 10 units.
        Assert.Contains("// B1, MiddleFloat, B2, M, B3: one skip over their 44 units.", genome);
        Assert.DoesNotContain("BitOperators.Flip", genome);
        Assert.Contains("global::GA.EnumOperators.ResetSingle(genome.__bits, 32, 2, 3, ref __rng);", genome);
    }

    public static TheoryData<string, string> InvalidSources => new()
    {
        { "GA001", "[Genome] public partial struct G { [Gene] public partial ref int N { get; } }" },
        { "GA004", "[Genome] public ref partial struct G { [Gene] public int N { get; set; } }" },
        { "GA008", "[Genome] public ref partial struct G { [Binary, Domain(0, 5)] public partial int N { get; set; } }" }, // no [Gene]
        { "GA006", "[Genome] public ref partial struct G { [Gene] public partial Span<float> X { get; } }" },
        { "GA007", "[Genome] public ref partial struct G { [Gene] public partial ref decimal X { get; } }" },
        { "GA007", "public record struct Mixed(float A, string B); [Genome] public ref partial struct G { [Gene] public partial ref Mixed X { get; } }" },
        { "GA008", "[Genome] public ref partial struct G { [Binary, Gene(Length = 3)] public partial Span<float> X { get; } }" },
        { "GA009", "[Genome] public ref partial struct G { [Gene, Domain(5, -5)] public partial ref float X { get; } }" },
        { "GA011", "[Genome] public ref partial struct G { [Gene, GaussianMutation, RandomResetMutation] public partial ref float X { get; } }" },
        { "GA012", "[Genome] public ref partial struct G { [Gene, CreepMutation] public partial ref float X { get; } }" },
        { "GA012", "[Genome] public ref partial struct G { [Binary, Gene, BlendCrossover] public partial float X { get; set; } }" },
        { "GA013", "public struct Op { } [Genome] public ref partial struct G { [Gene, Mutation<Op>] public partial ref float X { get; } }" },
        { "GA014", "[Genome] public ref partial struct G { [Gene] public partial ref float X { get; } } [Problem] public sealed partial class P { }" },
        { "GA015", "[Genome] public readonly ref partial struct G { [Gene] public partial ref float X { get; } } [Problem] public sealed partial class P { [Fitness] public float A(G g) => 0; [Fitness] public float B(G g) => 0; }" },
        { "GA016", "[Genome] public readonly ref partial struct G { [Gene] public partial ref float X { get; } [Fitness] public int F() => 0; }" },
        { "GA017", "[Genome] public ref partial struct G { [Gene] public partial ref float X { get; } [Fitness] public float F() => X; }" },
        { "GA018", "[Genome] public ref partial struct G { [Gene] public partial ref float X { get; } public void Mutate() { } }" },
        { "GA018", "[Genome] public ref partial struct G { [Gene] public partial ref float X { get; } public void DifferentialRecombine() { } }" },
        { "GA018", "[Genome] public ref partial struct G { [Gene] public partial ref float X { get; } public void MutateSpan() { } }" },
        { "GA029", "public record struct GenericPair<T>(int Id, T Val); [Genome] public ref partial struct G { [Gene(Length = 4)] public partial Span<GenericPair<float>> X { get; } }" },
        { "GA019", "[Genome] public ref partial struct G { }" },
        { "GA020", "[Problem] public partial struct P { }" },
        { "GA021", "[Genome] public ref partial struct G { [Gene] public partial ref float X { get; } } [Problem] public partial class P { [Fitness] public float F(G g) => 0; }" },
        { "GA022", "[Problem] public sealed partial class P { [Fitness] public float F(int x) => 0; }" },
        { "GA024", "[Genome] public readonly ref partial struct G { [Gene] public partial ref float X { get; } } [Problem] public sealed partial class P { [Fitness] public float F(G g) => 0; [Options] public int O() => 0; }" },
        { "GA024", "[Genome] public readonly ref partial struct G { [Gene] public partial ref float X { get; } [Fitness] public float F() => 0; [Options] public GaOptions O(GaOptions d) => d; }" },
        { "GA025", "[Genome] public readonly ref partial struct G { [Gene] public partial ref float X { get; } } [Problem] public sealed partial class P { [Fitness] public float F(G g) => 0; [Options] public GaOptions A() => new(); [Options] public GaOptions B() => new(); }" },
        { "GA026", "[Genome] public readonly ref partial struct G { [Gene] public partial ref float X { get; } } [Genome] public readonly ref partial struct H { [Gene] public partial ref float X { get; } } [Problem] public sealed partial class P { [Fitness] public float F(G g) => 0; [Options(typeof(H))] public GaOptions O() => new(); }" },
        { "GA027", "[Genome] public readonly ref partial struct G { [Gene] public partial ref float X { get; } [Options] public static GaOptions O(GaOptions d) => d; }" },
        { "GA023", "[Genome] public readonly ref partial struct G { [Gene] public partial ref float X { get; } [Fitness] public float F(int data) => 0; }" },
        { "GA028", "[Genome] public ref partial struct G { [Gene, Domain(-3e9, 3e9)] public partial ref int X { get; } }" },
        { "GA029", "[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Explicit)] public struct E { [System.Runtime.InteropServices.FieldOffset(0)] public float A; [System.Runtime.InteropServices.FieldOffset(0)] public float B; } [Genome] public ref partial struct G { [Gene] public partial ref E X { get; } }" },
        { "GA030", "public interface IOp : IMutation<float> { } [Genome] public ref partial struct G { [Gene, Mutation<IOp>] public partial ref float X { get; } }" },
        { "GA031", "[Genome] internal readonly ref partial struct G { [Gene] public partial ref float X { get; } } [Problem] public sealed partial class P { [Fitness] internal float F(G g) => 0; }" },
        { "GA032", "[Genome] public ref partial struct G { [Gene] public partial ref float X { get; } [Domain(0, 1)] public float Y { get; set; } }" },
        { "GA033", "[Genome] public ref partial struct G { [Gene] public partial ref int X { get; } }" },
        { "GA033", "[Genome] public ref partial struct G { [Binary(Bits = 4), Gene] public partial int X { get; set; } }" },
        { "GA034", "public enum E { A, B } [Genome] public ref partial struct G { [Binary, Gene] public partial E X { get; set; } }" },
        { "GA034", "public enum E { A, B } [Genome] public ref partial struct G { [Gene(Length = 3), Domain(0, 1)] public partial Span<E> X { get; } }" },
        { "GA034", "public enum E { A, B } [Genome] public ref partial struct G { [Gene] public partial ref E X { get; } }" },
        { "GA034", "public enum E { A, B } [Genome] public ref partial struct G { [Gene, Domain(0, 1)] public partial E X { get; set; } }" },
        { "GA034", "public enum E { } [Genome] public ref partial struct G { [Gene] public partial E X { get; set; } }" },
        { "GA012", "public enum E { A, B } [Genome] public ref partial struct G { [Gene, CreepMutation] public partial E X { get; set; } }" },
        { "GA035", "[Genome] public readonly ref partial struct G { [Gene] public partial ref float X { get; } } [Problem] public sealed partial class P { [Fitness] public float F(G g) => 0; [Constraint] public bool C(G g) => true; }" },
        { "GA035", "[Genome] public readonly ref partial struct G { [Gene] public partial ref float X { get; } } [Problem] public sealed partial class P { [Fitness] public float F(G g) => 0; [Constraint] public static float C(G g) => 0; }" },
        { "GA035", "[Genome] public readonly ref partial struct G { [Gene] public partial ref float X { get; } } [Problem] public sealed partial class P { [Fitness] public float F(G g) => 0; [Constraint] public float C() => 0; }" },
        { "GA035", "[Genome] public readonly ref partial struct G { [Gene] public partial ref float X { get; } } [Problem] public sealed partial class P { [Fitness] public float F(G g) => 0; [Constraint] public float C(ref G g) => 0; }" },
        { "GA035", "[Genome] public readonly ref partial struct G { [Gene] public partial ref float X { get; } } [Problem] public sealed partial class P { [Fitness] public float F(G g) => 0; [Repair] public int R(G g) => 0; }" },
        { "GA035", "[Genome] public readonly ref partial struct G { [Gene] public partial ref float X { get; } } [Problem] public sealed partial class P { [Fitness] public float F(G g) => 0; [Repair] public void R(G g, Rng rng) { } }" },
        { "GA035", "[Genome] public readonly ref partial struct G { [Gene] public partial ref float X { get; } } [Problem] public sealed partial class P { [Fitness] public float F(G g) => 0; [Repair] public void R(G g, ref int x) { } }" },
        { "GA035", "[Genome] public readonly ref partial struct G { [Gene] public partial ref float X { get; } } [Problem] public sealed partial class P { [Fitness] public float F(G g) => 0; [Constraint, Repair] public void R(G g) { } }" },
        { "GA036", "[Genome] public readonly ref partial struct G { [Gene] public partial ref float X { get; } } [Genome] public readonly ref partial struct H { [Gene] public partial ref float X { get; } } [Problem] public sealed partial class P { [Fitness] public float F(G g) => 0; [Constraint] public float C(H h) => 0; }" },
        { "GA036", "[Genome] public readonly ref partial struct G { [Gene] public partial ref float X { get; } } [Genome] public readonly ref partial struct H { [Gene] public partial ref float X { get; } } [Problem] public sealed partial class P { [Fitness] public float F(G g) => 0; [Repair] public void R(H h) { } }" },
        { "GA037", "[Genome] public readonly ref partial struct G { [Gene] public partial ref float X { get; } } [Problem] public sealed partial class P { [Fitness] public float F(G g) => 0; [Repair] public void A(G g) { } [Repair] public void B(G g) { } }" },
        { "GA038", "[Genome] public readonly ref partial struct H { [Gene] public partial ref float X { get; } [Constraint] public float C() => 0; }" },
        { "GA038", "[Genome] public readonly ref partial struct H { [Gene] public partial ref float X { get; } [Repair] public void R() { } }" },
        { "GA035", "[Genome] public readonly ref partial struct G { [Gene] public partial ref float X { get; } } [Problem] public sealed partial class P { [Fitness] public float F(G g) => 0; [Initialize] public void I(G g) { } }" },
        { "GA035", "[Genome] public readonly ref partial struct G { [Gene] public partial ref float X { get; } } [Problem] public sealed partial class P { [Fitness] public float F(G g) => 0; [Initialize] public void I(G g, float x) { } }" },
        { "GA035", "[Genome] public readonly ref partial struct G { [Gene] public partial ref float X { get; } } [Problem] public sealed partial class P { [Fitness] public float F(G g) => 0; [Initialize] public void I(G g, ref int i) { } }" },
        { "GA035", "[Genome] public readonly ref partial struct G { [Gene] public partial ref float X { get; } } [Problem] public sealed partial class P { [Fitness] public float F(G g) => 0; [Initialize] public void I(G g, Rng rng) { } }" },
        { "GA035", "[Genome] public readonly ref partial struct G { [Gene] public partial ref float X { get; } } [Problem] public sealed partial class P { [Fitness] public float F(G g) => 0; [Initialize] public void I(G g, ref Rng rng, int index) { } }" },
        { "GA035", "[Genome] public readonly ref partial struct G { [Gene] public partial ref float X { get; } } [Problem] public sealed partial class P { [Fitness] public float F(G g) => 0; [Initialize] public void I(G g, int a, int b) { } }" },
        { "GA035", "[Genome] public readonly ref partial struct G { [Gene] public partial ref float X { get; } } [Problem] public sealed partial class P { [Fitness] public float F(G g) => 0; [Initialize] public int I(G g, int index) => 0; }" },
        { "GA035", "[Genome] public readonly ref partial struct G { [Gene] public partial ref float X { get; } } [Problem] public sealed partial class P { [Fitness] public float F(G g) => 0; [Initialize] public static void I(G g, int index) { } }" },
        { "GA035", "[Genome] public readonly ref partial struct G { [Gene] public partial ref float X { get; } } [Problem] public sealed partial class P { [Fitness] public float F(G g) => 0; [Initialize, Repair] public void I(G g, int index) { } }" },
        { "GA036", "[Genome] public readonly ref partial struct G { [Gene] public partial ref float X { get; } } [Genome] public readonly ref partial struct H { [Gene] public partial ref float X { get; } } [Problem] public sealed partial class P { [Fitness] public float F(G g) => 0; [Initialize] public void I(H h, int index) { } }" },
        { "GA037", "[Genome] public readonly ref partial struct G { [Gene] public partial ref float X { get; } } [Problem] public sealed partial class P { [Fitness] public float F(G g) => 0; [Initialize] public void A(G g, int index) { } [Initialize] public void B(G g, ref Rng rng) { } }" },
        { "GA038", "[Genome] public readonly ref partial struct H { [Gene] public partial ref float X { get; } [Initialize] public void I(int index) { } }" },
        { "GA012", "public enum E { A, B } [Genome] public ref partial struct G { [Gene, SinglePointCrossover] public partial E X { get; set; } }" },
        { "GA042", "[Genome] public ref partial struct G { [Gene(MutationRateFactor = -1)] public partial ref float X { get; } }" },
        { "GA042", "[Genome] public ref partial struct G { [Gene(MutationRateFactor = double.NaN)] public partial ref float X { get; } }" },
        { "GA042", "[Genome] public ref partial struct G { [Gene(MutationRateFactor = double.PositiveInfinity), Domain(0, 3)] public partial ref int X { get; } }" },
        { "GA042", "[Genome] public ref partial struct G { [Binary, Gene(MutationRateFactor = -0.5), Domain(0, 1)] public partial float X { get; set; } }" },
        { "GA042", "public enum E { A, B } [Genome] public ref partial struct G { [Gene(MutationRateFactor = -2)] public partial E X { get; set; } }" },
    };

    [Theory]
    [MemberData(nameof(InvalidSources))]
    public void Reports_diagnostic(string id, string source)
    {
        var result = Run(source);
        Assert.Contains(result.GeneratorDiagnostics, d => d.Id == id);
    }

    [Theory]
    [InlineData("int index")]
    [InlineData("ref Rng rng")]
    [InlineData("int index, ref Rng rng")]
    public void Accepts_initialize_signatures(string parameters)
    {
        var result = Run("[Genome] public readonly ref partial struct G { [Gene] public partial ref float X { get; } } " +
            $"[Problem] public sealed partial class P {{ [Fitness] public float F(G g) => 0; [Initialize] public void I(in G g, {parameters}) {{ }} }}");
        Assert.Empty(result.GeneratorDiagnostics);
        Assert.Empty(result.CompilationErrors);
        Assert.Contains(result.Sources, s => s.Contains("IProblem<global::G>.Initialize"));
    }

    [Fact]
    public void Problems_without_initialize_emit_no_initialize_member()
    {
        var result = Run(ValidSource);
        Assert.DoesNotContain(result.Sources, s => s.Contains(".Initialize("));
    }

    [Theory]
    [InlineData("[Genome] public ref partial struct G { [Gene] public partial ref int X { get; } }")]
    [InlineData("[Genome] public ref partial struct G { [Gene] public partial ref decimal X { get; } }")]
    public void Invalid_only_gene_does_not_also_report_empty_genome(string source)
    {
        var result = Run(source);
        Assert.NotEmpty(result.GeneratorDiagnostics);
        Assert.DoesNotContain(result.GeneratorDiagnostics, d => d.Id == "GA019");
    }

    [Theory]
    [InlineData("[Genome] public ref partial struct G { [Gene] public partial ref float Ok { get; } [Gene] public partial Span<float> Bad { get; } }")]
    [InlineData("[Genome] public ref partial struct G { [Gene] public partial ref decimal Bad { get; } [Binary, Gene, Domain(9, 1)] public partial int Worse { get; set; } }")]
    public void Invalid_genes_do_not_cause_cascading_compiler_errors(string source)
    {
        var result = Run(source);
        Assert.NotEmpty(result.GeneratorDiagnostics);
        Assert.Empty(result.CompilationErrors);
    }

    [Fact]
    public void Factor_one_generates_the_same_code_as_no_factor()
    {
        const string body = "public enum E {{ A, B, C }} [Genome] public readonly ref partial struct G {{ " +
            "[Gene(Length = 20{0}), Domain(-1, 1)] public partial Span<float> S {{ get; }} " +
            "[Binary(Bits = 20), Gene({1}), Domain(0, 1)] public partial float B {{ get; set; }} " +
            "[Gene({1})] public partial E M {{ get; set; }} }}";
        var plain = Run(string.Format(body, "", ""));
        var one = Run(string.Format(body, ", MutationRateFactor = 1", "MutationRateFactor = 1"));
        Assert.Empty(plain.CompilationErrors);
        Assert.Equal(plain.Sources, one.Sources);
        string g = plain.Sources.Single();
        Assert.Contains("// S, B, M: one skip over their 41 units.", g);
        Assert.DoesNotContain("MutationRateFactor", g);
    }

    [Fact]
    public void Rate_factor_is_emitted_and_documented()
    {
        var result = Run("""
            public enum E { A, B, C }
            [Genome]
            public readonly ref partial struct G
            {
                [Gene(Length = 20, MutationRateFactor = 0.5), Domain(-1, 1)] public partial Span<float> S { get; }
                [Gene(Length = 20, MutationRateFactor = 0.5), Domain(-1, 1)] public partial Span<float> T { get; }
                [Binary(Bits = 20), Gene(MutationRateFactor = 2), Domain(0, 1)] public partial float B1 { get; set; }
                [Binary(Bits = 20), Gene(MutationRateFactor = 3), Domain(0, 1)] public partial float B2 { get; set; }
                [Gene(MutationRateFactor = 0)] public partial E Frozen { get; set; }
            }
            """);
        Assert.Empty(result.GeneratorDiagnostics);
        Assert.Empty(result.CompilationErrors);
        string g = result.Sources.Single();
        // S and T share a factor: one scaled rate and one scaled skip.
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(g, @"var skip1 = "));
        Assert.Contains("// S, T: one skip over their 40 units, rate × 0.5.", g);
        Assert.Contains("skip1.Next(ref __rng)", g);
        Assert.Contains("// B1: bits [0, 20), bit flip, rate × 2.", g);   // different factors: not merged
        Assert.Contains("// B2: bits [20, 40), bit flip, rate × 3.", g);
        Assert.Contains("// Frozen: bits [40, 42), random reset, never mutated (MutationRateFactor = 0).", g);
        Assert.DoesNotContain("EnumOperators.Reset", g);
        Assert.Contains("MutationRateFactor = 0.5: effective rate = min(1, mutation rate × 0.5)", g);
        Assert.Contains("MutationRateFactor = 0: never mutated (crossover still applies)", g);
    }

    [Fact]
    public void Adjacent_binary_genes_merge_only_with_the_same_factor()
    {
        var result = Run("""
            [Genome]
            public readonly ref partial struct G
            {
                [Binary(Bits = 12), Gene(MutationRateFactor = 2), Domain(0, 1)] public partial float A { get; set; }
                [Binary(Bits = 12), Gene(MutationRateFactor = 2), Domain(0, 1)] public partial float B { get; set; }
                [Binary(Bits = 12), Gene, Domain(0, 1)] public partial float C { get; set; }
            }
            """);
        Assert.Empty(result.CompilationErrors);
        string g = result.Sources.Single();
        Assert.Contains("// A, B: bits [0, 24), bit flip, rate × 2.", g);
        Assert.Contains("// C: bits [24, 36), bit flip.", g);
    }

    [Fact]
    public void Atomic_crossover_is_documented_per_item_or_per_scalar()
    {
        var result = Run("""
            public record struct Pt(float X, float Y);
            [Genome]
            public readonly ref partial struct G
            {
                [Gene(Length = 4), Domain(0, 1), UniformCrossover] public partial Span<Pt> A { get; }
                [Gene(Length = 4), Domain(0, 1), SinglePointCrossover(PerScalar = true)] public partial Span<Pt> B { get; }
                [Gene(Length = 4), Domain(0, 1), TwoPointCrossover] public partial Span<Pt> C { get; }
                [Gene(Length = 4), Domain(0, 1), UniformCrossover] public partial Span<float> D { get; }
            }
            """);
        Assert.Empty(result.GeneratorDiagnostics);
        Assert.Empty(result.CompilationErrors);
        string g = result.Sources.Single();
        Assert.Contains("CrossoverOperators.Uniform<global::Pt>(", g);
        Assert.Contains("CrossoverOperators.SinglePoint<float>(", g);
        Assert.Contains("CrossoverOperators.TwoPoint<global::Pt>(", g);
        Assert.Contains("CrossoverOperators.Uniform<float>(", g);
        Assert.Contains("uniform, per item.", g);
        Assert.Contains("single point, per scalar.", g);
        Assert.Contains("two point, per item.", g);
        Assert.Contains("uniform: each whole item (Pt) taken from a random parent", g);
        Assert.Contains("single point: prefix from parent A, suffix from parent B (per scalar: the cut may fall inside an item)", g);
        Assert.Contains("(cuts between items)", g);
    }

    [Fact]
    public void Blx_reals_count_twice_in_the_default_mutation_rate()
    {
        static string Generate(string attributes) => Run($$"""
            [Genome]
            public readonly ref partial struct G
            {
                [Gene(Length = 4), Domain(-1, 1){{attributes}}] public partial Span<double> X { get; }
                [Gene, Domain(0, 9)] public partial ref int N { get; }
            }
            """).Sources.Single();

        // BLX (the default): U = 5, B = 4, so 1 / 9.
        string blx = Generate("");
        Assert.Contains("mutation rate 1/9", blx);
        Assert.Contains("MutationRate = global::GA.Rate.Fixed(0.11111111f)", blx);
        // SBX and arithmetic crossovers keep 1 / U; so does a sequence mutation, which makes the gene one unit.
        Assert.Contains("mutation rate 1/5", Generate(", SbxCrossover"));
        Assert.Contains("mutation rate 1/5", Generate(", ArithmeticCrossover"));
        Assert.Contains("MutationRate    0.2 = 1 / U = 0.5, capped at 0.2", Generate(", SwapMutation"));
    }
}
