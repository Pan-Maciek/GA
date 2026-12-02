namespace GA.Tests;

public readonly record struct SumResult([Fitness(Goal.Minimize)] int Negative, [Constraint] double Capacity, [Constraint] float First, string? Note = null);

/// <summary>CappedSum with one call per genome, plus a separate constraint.</summary>
[Problem]
public sealed partial class FusedSum
{
    public int Calls, Canvases;
    public bool Extra;

    [Workspace] private int[] CreateA() { Interlocked.Increment(ref Canvases); return new int[4]; }
    [Workspace("scratch")] private static int[] CreateB() => new int[1];
    [Workspace] private static List<string?> CreateList() => [];

    [Evaluate]
    public SumResult Evaluate(in Counts g, [Workspace(nameof(CreateA))] int[] copy, [Workspace("scratch")] int[] calls)
    {
        Interlocked.Increment(ref Calls);
        Assert.Equal(4, copy.Length);
        Assert.Single(calls);
        g.X.CopyTo(copy);
        int sum = copy.Sum();
        return new(-sum, sum - 10, 3 - copy[0]);
    }

    [Constraint]
    public double Second(Counts g, List<string?> list) => Extra ? 1 - g.X[1] + list.Count : 0;

    [Repair]
    public void Keep(Counts g, [Workspace("scratch")] int[] scratch, ref Rng rng, List<string?> list) { }
}

public struct FieldResult
{
    [Fitness] public float Value;
    public int Ignored;
    [Constraint] public readonly double Violation => Value == 7 ? double.NaN : -1;
}

[Problem]
public sealed partial class FieldResultProblem
{
    [Evaluate] public FieldResult Evaluate(Counts g) => new() { Value = g.X[0] == 9 ? float.NaN : g.X[0] };
}

/// <summary>No constraints at all.</summary>
[Problem]
public sealed partial class FitnessOnlyResult
{
    public readonly ref struct Result(int sum)
    {
        [Fitness] public int Sum { get; } = sum;
    }

    [Evaluate] public Result Evaluate(Counts g) => new(g.Sum());
}

[Collection("AllocationRegression")]
public partial class EvaluateAllocationTests
{
    [Problem]
    public sealed partial class Buffered
    {
        [Workspace] private static int[] Create() => new int[4];

        [Evaluate]
        public SumResult Evaluate(Counts g, int[] copy)
        {
            g.X.CopyTo(copy);
            return new(copy[0] + copy[1], copy[2] - 5, copy[3] - 5);
        }
    }

    [Fact]
    public void Steps_with_a_result_struct_and_a_workspace_do_not_allocate()
    {
        var ga = new GeneticAlgorithm<Counts>(new Buffered(), o => o with { Seed = 1, PopulationSize = 100, Parallel = false });
        ga.Run(60);
        long before = GC.GetAllocatedBytesForCurrentThread();
        ga.Run(300);
        Assert.Equal(0, (GC.GetAllocatedBytesForCurrentThread() - before) / 300);
    }
}

public class EvaluateAndWorkspaceTests
{
    [Fact]
    public void Evaluate_gives_the_same_run_as_separate_methods_with_one_call_per_genome()
    {
        var fused = new FusedSum();
        var a = new GeneticAlgorithm<Counts>(fused, o => o with { Seed = 1, PopulationSize = 100, EliteCount = 2 });
        var b = new GeneticAlgorithm<Counts>(new CappedSum(), o => o with { Seed = 1, PopulationSize = 100, EliteCount = 2 });
        a.Run(30);
        b.Run(30);
        Assert.Equal(b.Scores.ToArray(), a.Scores.ToArray());
        Assert.Equal(b.Violations.ToArray(), a.Violations.ToArray());
        Assert.Equal(-10, a.BestFitness);
        Assert.Equal(100 + 30 * 98, fused.Calls);
        Assert.InRange(fused.Canvases, 1, 100); // one per thread that took part, not one per genome
    }

    [Fact]
    public void All_three_evaluation_methods_agree()
    {
        var problem = new FusedSum { Extra = true };
        var p = (IProblem<Counts>)problem;
        Assert.True(p.HasConstraints);
        Assert.Equal(Goal.Minimize, p.Goal);
        var storage = PopulationStorage.For<Counts>(2);
        int[] x = [1, 0, 5, 6], y = [3, 2, 0, 0];
        x.CopyTo(storage.View<Counts>(0).X);
        y.CopyTo(storage.View<Counts>(1).X);
        double[] scores = new double[2], violations = new double[2], fusedScores = new double[2], fusedViolations = new double[2];
        p.Evaluate(storage, scores, 0, 2);
        p.EvaluateConstraints(storage, violations, 0, 2);
        p.Evaluate(storage, fusedScores, fusedViolations, 0, 2);
        Assert.Equal([12, 5], scores);
        Assert.Equal([2 + 2 + 1, 0], violations); // capacity, first, second; each clamped on its own
        Assert.Equal(scores, fusedScores);
        Assert.Equal(violations, fusedViolations);
    }

    [Fact]
    public void Fields_and_computed_properties_work_and_nan_is_mapped()
    {
        var p = (IProblem<Counts>)new FieldResultProblem();
        var storage = PopulationStorage.For<Counts>(3);
        (storage.View<Counts>(0).X[0], storage.View<Counts>(1).X[0], storage.View<Counts>(2).X[0]) = (2, 7, 9);
        double[] scores = new double[3], violations = new double[3];
        p.Evaluate(storage, scores, violations, 0, 3);
        Assert.Equal([2, 7, double.NegativeInfinity], scores);
        Assert.Equal([0, double.PositiveInfinity, 0], violations);
    }

    [Fact]
    public void A_result_without_constraints_is_unconstrained()
    {
        var problem = new FitnessOnlyResult();
        Assert.False(((IProblem<Counts>)problem).HasConstraints);
        var ga = new GeneticAlgorithm<Counts>(problem, o => o with { Seed = 1 });
        ga.Run(100);
        Assert.Equal(40, ga.BestFitness);
        Assert.True(ga.BestIsFeasible);
    }

    [Fact]
    public void Every_problem_instance_has_its_own_workspaces()
    {
        FusedSum a = new(), b = new();
        foreach (var problem in new[] { a, b, a, b })
            new GeneticAlgorithm<Counts>(problem, o => o with { Seed = 1, PopulationSize = 20, Parallel = false }).Run(3);
        Assert.Equal((1, 1), (a.Canvases, b.Canvases));
    }

    private const string Genome = "[Genome] public readonly ref partial struct G { [Gene] public partial ref float X { get; } } ";
    private const string Result = "public record struct R([Fitness] double F, [Constraint] double C); ";

    [Theory]
    [InlineData("GA052", "", "[Evaluate] public double E(G g) => 0;")]
    [InlineData("GA052", "", "[Evaluate] public (double F, double C) E(G g) => default;")]
    [InlineData("GA052", "public record struct R([Constraint] double C);", "[Evaluate] public R E(G g) => default;")]
    [InlineData("GA052", "public record struct R([Fitness] double A, [Fitness] double B);", "[Evaluate] public R E(G g) => default;")]
    [InlineData("GA052", "public record struct R([Fitness] string F);", "[Evaluate] public R E(G g) => default;")]
    [InlineData("GA052", "public record struct R([Fitness, Constraint] double F);", "[Evaluate] public R E(G g) => default;")]
    [InlineData("GA052", "public struct R { [Fitness] private double F; }", "[Evaluate] public R E(G g) => default;")]
    [InlineData("GA052", "public struct R { [Fitness] public static double F; }", "[Evaluate] public R E(G g) => default;")]
    [InlineData("GA052", "public struct R([Constraint] double c) { [Fitness] public double F => c; }", "[Evaluate] public R E(G g) => default;")]
    [InlineData("GA052", "public record class R([Fitness] double F);", "[Evaluate] public R E(G g) => default!;")]
    [InlineData("GA052", Result, "[Evaluate] public R E(G g, int i) => default;")]
    [InlineData("GA052", Result, "[Evaluate] public R E() => default;")]
    [InlineData("GA052", Result, "[Evaluate] public static R E(G g) => default;")]
    [InlineData("GA052", Result, "[Evaluate, Fitness] public R E(G g) => default;")]
    [InlineData("GA015", Result, "[Evaluate] public R E(G g) => default; [Fitness] public double F(G g) => 0;")]
    [InlineData("GA016", "", "[Fitness] public double F(G g) => 0; [Fitness] public double Q => 0;")]
    [InlineData("GA035", "", "[Fitness] public double F(G g) => 0; [Constraint] public double Q;")]
    [InlineData("GA022", "", "[Fitness] public double F(G g, int[] a) => 0;")]
    [InlineData("GA035", "", "[Fitness] public double F(G g) => 0; [Constraint] public double C(G g, int[] a) => 0;")]
    [InlineData("GA035", "", "[Fitness] public double F(G g) => 0; [Repair] public void C(G g, ref Rng a, ref Rng b) { }")]
    [InlineData("GA053", "", "[Workspace] int[] A() => []; [Workspace] int[] B() => []; [Fitness] public double F(G g, int[] a) => 0;")]
    [InlineData("GA053", "", "[Workspace] int[] A() => []; [Fitness] public double F(G g, [Workspace(\"B\")] int[] a) => 0;")]
    [InlineData("GA053", "", "[Workspace] int[] A() => []; [Fitness] public double F(G g, [Workspace(\"A\")] long[] a) => 0;")]
    [InlineData("GA053", "", "[Workspace] int[] A() => []; [Fitness] public double F(G g, int[] a, int[] b) => 0;")]
    [InlineData("GA053", "", "[Workspace] int[] A() => []; [Fitness] public double F(G g, ref int[] a) => 0;")]
    [InlineData("GA053", "", "[Fitness] public double F(G g) => 0; [Workspace] int[] A(int n) => [];")]
    [InlineData("GA053", "", "[Fitness] public double F(G g) => 0; [Workspace] int A() => 0;")]
    [InlineData("GA053", "", "[Fitness] public double F(G g) => 0; [Workspace(\"x\")] int[] A() => []; [Workspace(\"x\")] long[] B() => [];")]
    public void Invalid_declarations_are_reported(string id, string types, string members)
    {
        var result = GeneratorTests.Run(Genome + types + " [Problem] public sealed partial class P { " + members + " }");
        Assert.Equal(id, Assert.Single(result.GeneratorDiagnostics, d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).Id);
        Assert.Empty(result.CompilationErrors);
    }

    [Theory]
    [InlineData("[Evaluate] public readonly R E() => default;")]
    [InlineData("[Workspace] public readonly int[] E() => null!;")]
    public void Problem_attributes_on_a_genome_are_reported(string member)
    {
        var result = GeneratorTests.Run(Result + "[Genome] public ref partial struct G { [Gene] public partial ref float X { get; } " + member + " }");
        Assert.Equal("GA038", Assert.Single(result.GeneratorDiagnostics).Id);
    }

    [Fact]
    public void Broken_results_do_not_crash_the_generator()
    {
        var result = GeneratorTests.Run(Genome + "[Problem] public sealed partial class P { [Evaluate] public Missing E(G g) => default; [Workspace(1)] Missing W() => null; [Workspace] Missing V( => null; }");
        Assert.NotEmpty(result.CompilationErrors);
    }

    [Fact]
    public void Keyword_members_and_workspaces_compile_without_warnings()
    {
        var result = GeneratorTests.Run("#nullable enable\n" + Genome + """
            public record struct R([Fitness(Goal.Minimize)] int @class, [Constraint] float @event);
            [Problem] public sealed partial class P(int size)
            {
                [Workspace] private System.Collections.Generic.List<string?> A() => new(size);
                [Evaluate] public R E(ref readonly G g, System.Collections.Generic.List<string?> list) => default;
            }
            """);
        Assert.Empty(result.GeneratorDiagnostics);
        Assert.Empty(result.CompilationErrors);
        Assert.Empty(result.CompilationWarnings);
        Assert.Contains("-(double)result.@class", result.Sources.Single(s => s.Contains("partial class P")));
    }
}
