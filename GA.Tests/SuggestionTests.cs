using System.Collections.Immutable;
using GA.Generators;
using Microsoft.CodeAnalysis.Diagnostics;

namespace GA.Tests;

[Genome]
public readonly ref partial struct ReadOnlyGenes
{
    [Gene(Length = 4), Domain(-1, 1)] public partial ReadOnlySpan<float> Weights { get; }
    [Permutation, Gene(Length = 6)] public partial ReadOnlySpan<int> Order { get; }

    [Fitness(Goal.Minimize)] public float Error() => Weights[0] * Weights[0] + Math.Abs(Order[0] - 3);
}

public class SuggestionTests
{
    [Fact]
    public void Read_only_span_genes_evolve()
    {
        var ga = GeneticAlgorithm.Create<ReadOnlyGenes>(o => o with { Seed = 1 });
        ga.Run(100);
        Assert.True(ga.BestFitness < 0.01, $"{ga.BestFitness}");
        Assert.Equal([0, 1, 2, 3, 4, 5], ga.Best.Order.ToArray().Order());
    }

    [Theory]
    [InlineData("[Gene(Length = 22), Domain(0, 255)] public partial Span<int> X { get; }", "byte")]
    [InlineData("[Gene(Length = 22), Domain(-1, 100)] public partial Span<int> X { get; }", "sbyte")]
    [InlineData("[Gene(Length = 32), Domain(0, 256)] public partial ReadOnlySpan<uint> X { get; }", "ushort")]
    [InlineData("[Gene(Length = 21), Domain(0, 255)] public partial Span<int> X { get; }", null)] // saves 63 bytes
    [InlineData("[Gene(Length = 500), Domain(-1, 40000)] public partial Span<int> X { get; }", null)]
    [InlineData("[Gene(Length = 500), Domain(0, 9)] public partial Span<byte> X { get; }", null)]
    [InlineData("[Permutation, Gene(Length = 100)] public partial Span<int> X { get; }", null)]
    public void Smaller_integer_types_are_suggested(string gene, string? type)
    {
        var result = GeneratorTests.Run("[Genome] public ref partial struct G { " + gene + " }");
        Assert.Empty(result.CompilationErrors);
        if (type is null)
        {
            Assert.Empty(result.GeneratorDiagnostics);
            return;
        }
        var hint = Assert.Single(result.GeneratorDiagnostics);
        Assert.Equal("GA047", hint.Id);
        Assert.Contains($"Span<{type}>", hint.GetMessage());
    }

    [Theory]
    // only read
    [InlineData(true, "return g.X[0].A + g.X.Length;")]
    [InlineData(true, "float s = 0; foreach (var p in g.X) s += p.A; return s;")]
    [InlineData(true, "var x = g.X; float s = 0; for (int i = 0; i < x.Length; i++) s += x[i].B; return s;")]
    [InlineData(true, "var x = g.X[1..]; var y = x.Slice(1); return y[^1].A;")]
    [InlineData(true, "ReadOnlySpan<P> x = g.X; return x[0].A;")]
    [InlineData(true, "return Read(g.X) + ReadItem(in g.X[0]);")]
    // written, or possibly written
    [InlineData(false, "g.X[0] = default; return 0;")]
    [InlineData(false, "g.X[0].A = 1; return 0;")]
    [InlineData(false, "g.X[0].A += 1; return 0;")]
    [InlineData(false, "g.X[0].A++; return 0;")]
    [InlineData(false, "foreach (ref var p in g.X) p.A = 1; return 0;")]
    [InlineData(false, "var x = g.X; x[0].A = 1; return 0;")]
    [InlineData(false, "Span<P> y; var x = g.X; y = x[1..]; y[0].A = 1; return 0;")]
    [InlineData(false, "ref var p = ref g.X[0]; p.A = 1; return 0;")]
    [InlineData(false, "g.X.Clear(); return 0;")]
    [InlineData(false, "Write(g.X); return 0;")]
    [InlineData(false, "WriteItem(ref g.X[0]); return 0;")]
    [InlineData(false, "(g.X[0], g.X[1]) = (g.X[1], g.X[0]); return 0;")]
    [InlineData(false, "g.X[0].Reset(); return 0;")]
    [InlineData(false, "return 0;")] // no use at all: nothing is known
    public async Task Read_only_spans_are_suggested_only_when_nothing_writes(bool expected, string body)
    {
        string source = $$"""
            public struct P { public float A, B; public void Reset() => A = 0; }
            [Genome] public readonly ref partial struct G { [Gene(Length = 4)] public partial Span<P> X { get; } }
            [Problem] public sealed partial class Q
            {
                [Fitness] public float F(G g) { {{body}} }
                static float Read(ReadOnlySpan<P> x) => x[0].A;
                static float ReadItem(in P p) => p.A;
                static void Write(Span<P> x) { }
                static void WriteItem(ref P p) { }
            }
            """;
        var hints = await Analyze(source);
        Assert.Equal(expected ? ["GA051"] : [], hints.Select(d => d.Id));
        if (!expected) return;

        // The suggestion must compile.
        var changed = GeneratorTests.Run(source.Replace("partial Span<P> X", "partial ReadOnlySpan<P> X"));
        Assert.Empty(changed.GeneratorDiagnostics);
        Assert.Empty(changed.CompilationErrors);
    }

    private static async Task<ImmutableArray<Microsoft.CodeAnalysis.Diagnostic>> Analyze(string source)
    {
        var compilation = GeneratorTests.Compile(source);
        Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error));
        return await compilation.WithAnalyzers([new ReadOnlySpanAnalyzer()]).GetAnalyzerDiagnosticsAsync();
    }
}
