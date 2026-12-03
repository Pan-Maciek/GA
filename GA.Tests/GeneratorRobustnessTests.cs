using System.Globalization;
using static GA.Tests.GeneratorTests;

namespace GA.Tests;

/// <summary>
/// The generator must never throw on incomplete or ill-typed code, must report a GA diagnostic instead
/// of emitting code that does not compile, and must produce the same output in every culture.
/// </summary>
public class GeneratorRobustnessTests
{
    private const string Header = "[Genome] public ref partial struct G { ";

    // ---- no exceptions (CS8785) on broken input ---------------------------------------------

    [Theory]
    [InlineData(Header + "[Gene(Length = \"x\")] public partial Span<float> X { get; } }")]
    [InlineData(Header + "[Gene, Domain(Undefined, 1)] public partial ref float X { get; } }")]
    [InlineData(Header + "[Gene, Domain(null, null)] public partial ref float X { get; } }")]
    [InlineData(Header + "[Gene, Domain(1)] public partial ref float X { get; } }")]
    [InlineData(Header + "[Gene, Domain(\"a\", \"b\")] public partial ref float X { get; } }")]
    [InlineData(Header + "[Binary(Bits = 1.5), Gene] public partial float X { get; set; } }")]
    [InlineData(Header + "[Binary(Bits = Missing), Gene] public partial float X { get; set; } }")]
    [InlineData(Header + "[Binary(Gray = 1), Gene] public partial float X { get; set; } }")]
    [InlineData(Header + "[Gene, GaussianMutation(\"a\")] public partial ref float X { get; } }")]
    [InlineData(Header + "[Gene, GaussianMutation(Missing)] public partial ref float X { get; } }")]
    [InlineData(Header + "[Gene, Mutation<Missing>] public partial ref float X { get; } }")]
    [InlineData(Header + "[Gene, Crossover<int>] public partial ref float X { get; } }")]
    [InlineData(Header + "[Gene] public partial ref float X { get; } [Fitness(Missing)] public readonly float F() => 0; }")]
    [InlineData(Header + "[Gene] public partial ref float X { get; } [Fitness((Goal)\"x\")] public readonly float F() => 0; }")]
    [InlineData(Header + "[Gene] public partial ref float X { get; } [Fitness] public readonly float F() => 0; [Options(typeof(Missing))] public static GaOptions O() => new(); }")]
    [InlineData(Header + "[Gene] public partial ref Missing X { get; } }")]
    [InlineData(Header + "[Gene] public partial ref float X { get; }")] // unterminated
    [InlineData("[Genome] public ref partial struct G { [Gene] public partial ref float X { get; } } [Problem] public sealed partial class P { [Fitness] public float F(Missing g) => 0; [Fitness] public float H(G g) => 0; [Options(typeof(Missing))] public GaOptions O() => new(); }")]
    public void Broken_input_does_not_crash_the_generator(string source)
    {
        // Run asserts that the generator did not throw (CS8785).
        var result = Run(source);
        Assert.NotEmpty(result.CompilationErrors.Concat(result.GeneratorDiagnostics));
    }

    [Fact]
    public void Attribute_on_two_partial_declarations_generates_once()
    {
        var result = Run(
            "[Genome] public readonly ref partial struct G { [Gene] public partial ref float X { get; } }",
            "[Genome] public readonly ref partial struct G { [Gene] public partial ref float Y { get; } }" +
            "[Problem] public sealed partial class P { [Fitness] public float F(G g) => g.X; }",
            "[Problem] public sealed partial class P { }");

        Assert.Equal(2, result.Sources.Length);
        Assert.All(result.CompilationErrors, e => Assert.Equal("CS0579", e.Id)); // duplicate attribute, reported by C#
        Assert.Equal(2, result.CompilationErrors.Length);
        Assert.Contains(result.Sources, s => s.Contains("ref float Y")); // both partial declarations' genes are seen
    }

    // ---- bounds and operator parameters -----------------------------------------------------

    [Theory]
    [InlineData("GA028", "[Gene, Domain(-3e9, 3e9)] public partial int X { get; set; }")]
    [InlineData("GA028", "[Gene, Domain(0.5, 10)] public partial ref int X { get; }")]
    [InlineData("GA028", "[Binary(Bits = 32), Gene, Domain(-3e9, 3e9)] public partial int X { get; set; }")]
    [InlineData("GA028", "[Binary, Gene, Domain(-3e9, 3e9)] public partial int X { get; set; }")]
    [InlineData("GA028", "[Gene, Domain(-1e50, 1e50)] public partial ref float X { get; }")]
    [InlineData("GA028", "[Gene, Domain(-3e38, 3e38)] public partial ref float X { get; }")]
    [InlineData("GA028", "[Binary, Gene, Domain(0, 1e39)] public partial float X { get; set; }")]
    [InlineData("GA028", "[Gene, Domain(-1e308, 1e308)] public partial ref double X { get; }")]
    [InlineData("GA009", "[Gene, Domain(double.NaN, 1)] public partial ref double X { get; }")]
    [InlineData("GA009", "[Gene, Domain(0, double.PositiveInfinity)] public partial ref double X { get; }")]
    [InlineData("GA009", "[Binary, Gene, Domain(5, -5)] public partial int X { get; set; }")]
    [InlineData("GA008", "[Binary(Bits = 0), Gene, Domain(0, 1)] public partial float X { get; set; }")]
    [InlineData("GA008", "[Binary(Bits = 53), Gene, Domain(0, 1)] public partial float X { get; set; }")]
    [InlineData("GA006", "[Gene, GaussianMutation(double.PositiveInfinity)] public partial ref double X { get; }")]
    [InlineData("GA006", "[Gene, GaussianMutation(1e40)] public partial ref float X { get; }")]
    [InlineData("GA006", "[Gene, BlendCrossover(double.NaN)] public partial ref double X { get; }")]
    [InlineData("GA006", "[Gene, SbxCrossover(double.PositiveInfinity)] public partial ref float X { get; }")]
    [InlineData("GA006", "[Gene(Length = int.MaxValue)] public partial Span<double> X { get; }")]
    public void Invalid_bounds_and_parameters_report_and_still_compile(string id, string gene)
    {
        var result = Run(Header + gene + " }");
        Assert.Contains(result.GeneratorDiagnostics, d => d.Id == id);
        Assert.Empty(result.CompilationErrors); // the gene becomes a throwing stub; no Infinityf, no CS1503
        Assert.DoesNotContain(result.Sources, s => s.Contains("Infinity") || s.Contains("NaN"));
    }

    [Fact]
    public void Extreme_but_representable_bounds_compile()
    {
        var result = Run(Header +
            "[Gene, Domain(-2147483648, 2147483647)] public partial int A { get; set; }" +
            "[Binary, Gene, Domain(-2147483648, 2147483647)] public partial int B { get; set; }" +
            "[Gene, Domain(-1e38, 1e38)] public partial ref float C { get; }" +
            "[Gene, Domain(-1e307, 1e307), GaussianMutation(1e-300)] public partial ref double D { get; }" +
            "[Gene, Domain(0.1, 0.30000000000000004)] public partial ref double E { get; } }");
        Assert.Empty(result.GeneratorDiagnostics);
        Assert.Empty(result.CompilationErrors);
        string genome = result.Sources.Single();
        Assert.Contains("-2147483648, 2147483647", genome);
        Assert.Contains("0.30000000000000004d", genome); // round-trip precision
        Assert.Contains("1E-300d", genome);
    }

    // ---- struct layout ----------------------------------------------------------------------

    [Theory]
    [InlineData("[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, Size = 64)] public struct S { public float A, B; }")]
    [InlineData("[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Explicit)] public struct S { [System.Runtime.InteropServices.FieldOffset(0)] public float A; [System.Runtime.InteropServices.FieldOffset(4)] public float B; }")]
    [InlineData("[System.Runtime.CompilerServices.InlineArray(1000000)] public struct S { private float _e; }")]
    [InlineData("[System.Runtime.CompilerServices.InlineArray(2000000)] public struct S { private bool _e; }")]
    [InlineData("[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, Size = 64)] public struct Inner { public float A; } public struct S { public Inner I; public float B; }")]
    public void Structs_with_non_default_layout_are_not_flattened(string declaration)
    {
        var result = Run(declaration + Header + "[Gene(Length = 2)] public partial Span<S> X { get; } }");
        Assert.Contains(result.GeneratorDiagnostics, d => d.Id == "GA029");
        Assert.Empty(result.CompilationErrors);
    }

    [Fact]
    public void Pack_and_default_layout_are_flattened()
    {
        var result = Run(
            "[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, Pack = 1)] public struct S { public float A, B; }" +
            Header + "[Gene(Length = 2)] public partial Span<S> X { get; } }");
        Assert.Empty(result.GeneratorDiagnostics);
        Assert.Empty(result.CompilationErrors);
        Assert.Contains("Unsafe.SizeOf<global::S>() != 2 * sizeof(float)", result.Sources.Single());
    }

    // ---- custom operators -------------------------------------------------------------------

    [Fact]
    public void Explicitly_implemented_custom_operators_compile()
    {
        var result = Run("""
            public struct M : IMutation<int> { static void IMutation<int>.Mutate(Span<int> g, int min, int max, float rate, ref Rng rng) { } }
            public sealed class C : ICrossover<int> { static void ICrossover<int>.Crossover(ReadOnlySpan<int> a, ReadOnlySpan<int> b, Span<int> c, int min, int max, ref Rng rng) { } }
            [Genome] public readonly ref partial struct G { [Gene(Length = 3), Domain(0, 5), Mutation<M>, Crossover<C>] public partial Span<int> X { get; } }
            """);
        Assert.Empty(result.GeneratorDiagnostics);
        Assert.Empty(result.CompilationErrors);
        Assert.Contains("__Mutate<global::M, int>(", result.Sources.Single());
    }

    [Fact]
    public void Abstract_custom_operator_is_rejected()
    {
        var result = Run("""
            public abstract class M : IMutation<float> { public static void Mutate(Span<float> g, float min, float max, float rate, ref Rng rng) { } }
            [Genome] public readonly ref partial struct G { [Gene, Mutation<M>] public partial ref float X { get; } }
            """);
        Assert.Contains(result.GeneratorDiagnostics, d => d.Id == "GA030");
        Assert.Empty(result.CompilationErrors);
    }

    // ---- accessors, readonly, ref readonly --------------------------------------------------

    [Fact]
    public void Generated_accessors_mirror_the_declaration()
    {
        var result = Run("""
            public record struct P(float X, float Y);
            [Genome] public ref partial struct G
            {
                [Gene] public partial float Init { get; init; }
                [Gene] public partial float PrivateSet { get; private set; }
                [Gene] public partial float PrivateGet { private get; set; }
                [Gene, Domain(0, 9)] public partial int ReadOnlyGet { readonly get; set; }
                [Gene] public readonly partial ref P ReadOnlyRef { get; }
                [Gene] internal partial ref readonly double Internal { get; }
                [Gene] public partial float SetOnly { set; }
                [Binary, Gene] public partial float BinaryInit { get; init; }
                [Binary, Gene, Domain(0, 9)] public partial int BinaryProtected { readonly get; private set; }
                [Gene] public partial ref decimal Invalid { get; }
                [Gene, Domain(5, -5)] public partial float InvalidInit { get; init; }
                [Gene, Domain(5, -5)] public partial float InvalidPrivate { readonly get; private set; }
            }
            """);
        Assert.Equal(["GA007", "GA009", "GA009"], result.GeneratorDiagnostics.Select(d => d.Id).Order());
        Assert.Empty(result.CompilationErrors);
        Assert.DoesNotContain(result.CompilationWarnings, w => w.Id.StartsWith("CS", StringComparison.Ordinal));
        string genome = result.Sources.Single();
        Assert.Contains("init => ", genome);
        Assert.Contains("private set => ", genome);
        Assert.Contains("readonly get => ", genome);
        Assert.Contains("public override readonly string ToString()", genome);
    }

    [Fact]
    public void Ref_readonly_fitness_parameter_gets_a_variable()
    {
        var result = Run("""
            [Genome] public ref partial struct G { [Gene] public partial ref float X { get; } }
            [Problem] public sealed partial class P { [Fitness] public float F(ref readonly G g) => 0; }
            [Problem] public sealed partial class Q { [Fitness] public float F(in G g) => 0; }
            """);
        Assert.Empty(result.GeneratorDiagnostics);
        Assert.Empty(result.CompilationErrors);
        Assert.Empty(result.CompilationWarnings); // CS9192/CS9193 for passing an rvalue
    }

    // ---- inconsistent accessibility ---------------------------------------------------------

    [Theory]
    [InlineData(false, "public", "public", "")]
    [InlineData(false, "internal", "internal", "")]
    [InlineData(false, "public", "internal", "")]
    [InlineData(true, "internal", "public", "")]
    [InlineData(true, "public", "public", "internal")] // genome nested in an internal class
    public void Genome_less_accessible_than_problem(bool reported, string genome, string problem, string outer)
    {
        string genomeDecl = $"[Genome] {genome} readonly ref partial struct G {{ [Gene] public partial ref float X {{ get; }} }}";
        string source = outer.Length == 0
            ? genomeDecl + $" [Problem] {problem} sealed partial class P {{ [Fitness] internal float F(G g) => 0; }}"
            : $"{outer} partial class O {{ {genomeDecl} }} [Problem] {problem} sealed partial class P {{ [Fitness] internal float F(O.G g) => 0; }}";
        var result = Run(source);
        Assert.Equal(reported, result.GeneratorDiagnostics.Any(d => d.Id == "GA031"));
        Assert.Empty(result.CompilationErrors); // never CS0060
    }

    [Fact]
    public void Private_genome_nested_in_private_problem_scope_compiles()
    {
        var result = Run("""
            public partial class Outer
            {
                [Genome] private readonly ref partial struct G { [Gene] public partial ref float X { get; } }
                [Problem] private sealed partial class P { [Fitness] public float F(G g) => 0; }
            }
            """);
        Assert.Empty(result.GeneratorDiagnostics);
        Assert.Empty(result.CompilationErrors);
    }

    // ---- invalid genomes keep their interface -----------------------------------------------

    [Fact]
    public void Invalid_genes_keep_the_interface_so_use_sites_compile()
    {
        var result = Run("""
            [Genome] public ref partial struct G
            {
                [Gene] public partial ref float Ok { get; }
                [Gene, Domain(1, 0)] public partial ref float Bad { get; }
                [Fitness] public readonly float F() => Ok;
            }
            [Genome] public ref partial struct H
            {
                [Gene, Domain(1, 0)] public partial ref float Bad { get; }
                [Fitness] public readonly int Wrong() => 0;
            }
            [Problem] public sealed partial class P { [Fitness] public float F(G g) => 0; [Fitness] public float F(H h) => 0; }
            public static class Use
            {
                public static void Run()
                {
                    var a = GeneticAlgorithm.Create<G>();
                    var b = GeneticAlgorithm.Create<H>();
                    var c = new GeneticAlgorithm<H>(new P());
                }
            }
            """);
        Assert.Equal(["GA009", "GA009", "GA016"], result.GeneratorDiagnostics.Select(d => d.Id).Order());
        Assert.Empty(result.CompilationErrors);
    }

    // ---- culture independence ---------------------------------------------------------------

    [Fact]
    public void Generated_code_and_diagnostics_do_not_depend_on_the_current_culture()
    {
        const string source = """
            public record struct P(double X, double Y);
            [Genome] public readonly ref partial struct G
            {
                [Gene(Length = 2), Domain(-1.5, 2.25), GaussianMutation(0.125)] public partial Span<P> A { get; }
                [Gene, Domain(-7, 9)] public partial ref int B { get; }
                [Binary(Bits = 10), Gene, Domain(-0.5, 0.75)] public partial double C { get; set; }
                [Gene, Domain(2.5, -2.5)] public partial ref float Bad { get; }
                [Fitness] public float F() => 0;
            }
            """;
        var invariant = WithCulture(CultureInfo.InvariantCulture, () => Run(source));
        foreach (var name in new[] { "pl-PL", "de-DE", "fa-IR", "sv-SE" })
        {
            var localized = WithCulture(new CultureInfo(name), () => Run(source));
            Assert.Equal(invariant.Sources, localized.Sources);
            Assert.Equal(
                invariant.GeneratorDiagnostics.Select(d => d.GetMessage(CultureInfo.InvariantCulture)),
                localized.GeneratorDiagnostics.Select(d => d.GetMessage(CultureInfo.InvariantCulture)));
        }
        Assert.Contains(invariant.GeneratorDiagnostics, d => d.GetMessage(CultureInfo.InvariantCulture).Contains("[2.5, -2.5]"));
    }

    [Fact]
    public void Generated_ToString_uses_the_invariant_culture()
    {
        WithCulture(new CultureInfo("pl-PL"), () =>
        {
            var storage = PopulationStorage.For<MixedGenome>(1);
            var g = storage.View<MixedGenome>(0);
            g.Weights[0] = 1.5f;
            g.Bias = -2.25;
            g.Level = -3;
            g.Positions[0] = new Vec3(0.5, 0, 0);

            string text = g.ToString();
            Assert.StartsWith("MixedGenome { Weights = [1.5, 0, 0, 0, 0], ", text);
            Assert.Contains("Bias = -2.25", text);
            Assert.Contains("Level = -3", text);

            var sphere = PopulationStorage.For<Sphere>(1);
            sphere.View<Sphere>(0).X[0] = 1.5f;
            Assert.StartsWith("Sphere { X = [1.5, 0,", sphere.View<Sphere>(0).ToString());
            return 0;
        });
    }

    // ---- end to end with the real generator (TestGenomes.cs) --------------------------------

    [Fact]
    public void Accessor_forms_and_explicit_operators_work_at_run_time()
    {
        var storage = PopulationStorage.For<AccessorForms>(3);
        var a = storage.View<AccessorForms>(0);
        var b = storage.View<AccessorForms>(1);
        var child = storage.View<AccessorForms>(2);
        a.Ops[0] = 0.25f;
        b.Ops[0] = 0.75f;
        a.SetPrivate(7);
        a.SetBin(1);

        Assert.Equal(7, a.Private);
        Assert.Equal(1f, a.Bin);

        var rng = new Rng(1);
        AccessorForms.Crossover(a, b, child, ref rng); // ExplicitTakeA copies parent A
        Assert.Equal(0.25f, child.Ops[0]);
        AccessorForms.Mutate(a, 1, ref rng);            // ExplicitToMin fills the minimum
        Assert.Equal([0f, 0f, 0f], a.Ops.ToArray());

        var ga = new GeneticAlgorithm<AccessorForms>(new RefReadOnlyProblem(), o => o with { PopulationSize = 20, Seed = 3 });
        ga.Run(2);
    }

    private static T WithCulture<T>(CultureInfo culture, Func<T> action)
    {
        var previous = CultureInfo.CurrentCulture;
        var previousUi = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = culture;
            return action();
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
            CultureInfo.CurrentUICulture = previousUi;
        }
    }
}
