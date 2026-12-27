namespace GA.Tests;

[Genome]
public readonly ref partial struct OpVec
{
    [Gene(Length = 6), Domain(-5, 5)]
    public partial Span<float> X { get; }
}

[Genome]
public readonly ref partial struct SizedOpTour
{
    [Permutation, Gene(Length = Gene.Runtime)]
    public partial Span<int> Order { get; }
}

/// <summary>Additive problem-aware [Mutation] + [Crossover] with [Workspace] and float rate.</summary>
[Problem]
public sealed partial class MemeticVecProblem(float target)
{
    public int MutationCalls;
    public int CrossoverCalls;
    public float LastRate;

    [Workspace]
    public static float[] Scratch() => new float[6];

    [Fitness(Goal.Minimize)]
    public double Score(OpVec g)
    {
        double sum = 0;
        var x = g.X;
        for (int i = 0; i < x.Length; i++)
        {
            double d = x[i] - target;
            sum += d * d;
        }
        return sum;
    }

    [Crossover]
    public void BiasedBlend(OpVec a, OpVec b, OpVec child, ref Rng rng, float[] scratch)
    {
        Interlocked.Increment(ref CrossoverCalls);
        var ax = a.X;
        var bx = b.X;
        var cx = child.X;
        for (int i = 0; i < cx.Length; i++)
        {
            scratch[i] = 0.5f * (ax[i] + bx[i]);
            cx[i] = Math.Clamp(scratch[i] + (rng.NextFloat() - 0.5f) * 0.1f, -5f, 5f);
        }
    }

    [Mutation]
    public void LocalStep(OpVec g, float rate, ref Rng rng, float[] scratch)
    {
        Interlocked.Increment(ref MutationCalls);
        Volatile.Write(ref LastRate, rate);
        var x = g.X;
        int idx = rng.NextInt(x.Length);
        scratch[idx] = x[idx];
        // Nudge one coordinate slightly toward the problem's target
        x[idx] = Math.Clamp(scratch[idx] + (target - scratch[idx]) * 0.15f, -5f, 5f);
    }
}

/// <summary>Problem-aware [Mutation(Replace = true)] that completely replaces TGenome.Mutate.</summary>
[Problem]
public sealed partial class ReplaceMutationProblem(float snapValue)
{
    [Fitness(Goal.Minimize)]
    public double Score(OpVec g)
    {
        double sum = 0;
        foreach (float v in g.X) sum += Math.Abs(v - snapValue);
        return sum;
    }

    [Mutation(Replace = true)]
    public void SnapAll(OpVec g)
    {
        g.X.Fill(snapValue);
    }
}

/// <summary>Runtime-sized permutation problem with problem-aware 2-opt local search [Mutation].</summary>
[Problem]
public sealed partial class TwoOptTspProblem(double[] xs, double[] ys, bool enableTwoOpt)
{
    [Shape]
    public SizedOpTour.Shape Shape() => new(orderLength: xs.Length);

    [Fitness(Goal.Minimize)]
    public double Length(SizedOpTour g)
    {
        var order = g.Order;
        double sum = 0;
        for (int i = 0; i < order.Length; i++)
        {
            int a = order[i], b = order[(i + 1) % order.Length];
            sum += Dist(a, b);
        }
        return sum;
    }

    [Mutation]
    public void TwoOpt(SizedOpTour g, ref Rng rng)
    {
        if (!enableTwoOpt) return;
        var order = g.Order;
        int n = order.Length;
        for (int tries = 0; tries < 12; tries++)
        {
            int i = rng.NextInt(n);
            int j = rng.NextInt(n);
            if (i > j) (i, j) = (j, i);
            if (j - i < 2 || (i == 0 && j == n - 1)) continue;
            int a = order[i], b = order[i + 1], c = order[j], d = order[(j + 1) % n];
            if (Dist(a, c) + Dist(b, d) + 1e-9 < Dist(a, b) + Dist(c, d))
                order.Slice(i + 1, j - i).Reverse();
        }
    }

    private double Dist(int a, int b)
    {
        double dx = xs[a] - xs[b], dy = ys[a] - ys[b];
        return Math.Sqrt(dx * dx + dy * dy);
    }
}

public readonly record struct OpQdResult(
    [Fitness(Goal.Minimize)] double Error,
    [Descriptor(-5, 5, Bins = 10)] double X0);

[Problem]
public sealed partial class ProblemOpQd(float target)
{
    public int MutationCalls;
    public int CrossoverCalls;

    [Evaluate]
    public OpQdResult Evaluate(OpVec g)
    {
        double sum = 0;
        var x = g.X;
        for (int i = 1; i < x.Length; i++)
        {
            double d = x[i] - target;
            sum += d * d;
        }
        return new(sum, x[0]);
    }

    [Crossover]
    public void Cross(OpVec a, OpVec b, OpVec child, ref Rng rng)
    {
        Interlocked.Increment(ref CrossoverCalls);
        for (int i = 0; i < child.X.Length; i++)
            child.X[i] = rng.NextFloat() < 0.5f ? a.X[i] : b.X[i];
    }

    [Mutation]
    public void Mut(OpVec g, ref Rng rng)
    {
        Interlocked.Increment(ref MutationCalls);
        int i = 1 + rng.NextInt(g.X.Length - 1);
        g.X[i] = Math.Clamp(g.X[i] + (target - g.X[i]) * 0.2f, -5f, 5f);
    }
}

public readonly record struct OpMoResult(
    [Objective(Goal.Minimize)] double A,
    [Objective(Goal.Minimize)] double B);

[Problem]
public sealed partial class ProblemOpNsga
{
    public int MutationCalls;
    public int CrossoverCalls;

    [Evaluate]
    public OpMoResult Evaluate(OpVec g) => new(g.X[0] * g.X[0], (g.X[0] - 2.0) * (g.X[0] - 2.0));

    [Crossover]
    public void Cross(OpVec a, OpVec b, OpVec child)
    {
        Interlocked.Increment(ref CrossoverCalls);
        for (int i = 0; i < child.X.Length; i++)
            child.X[i] = 0.5f * (a.X[i] + b.X[i]);
    }

    [Mutation]
    public void Mut(OpVec g, ref Rng rng)
    {
        Interlocked.Increment(ref MutationCalls);
        g.X[0] = Math.Clamp(g.X[0] + (rng.NextFloat() - 0.5f) * 0.3f, -5f, 5f);
    }
}

public class ProblemOperatorTests
{
    [Fact]
    public void Problem_mutation_and_crossover_run_deterministically_across_GA_and_Islands()
    {
        var pSerial = new MemeticVecProblem(1.5f);
        var pParallel = new MemeticVecProblem(1.5f);

        var gaSerial = new GeneticAlgorithm<OpVec>(pSerial, o => o with
        {
            PopulationSize = 40, Seed = 17, Parallel = false, MutationRate = Rate.Fixed(0.25f),
        });
        var gaParallel = new GeneticAlgorithm<OpVec>(pParallel, o => o with
        {
            PopulationSize = 40, Seed = 17, Parallel = true, MutationRate = Rate.Fixed(0.25f),
        });

        gaSerial.Run(15);
        gaParallel.Run(15);

        Assert.True(pSerial.MutationCalls > 0);
        Assert.True(pSerial.CrossoverCalls > 0);
        Assert.Equal(0.25f, pSerial.LastRate);
        Assert.Equal(gaSerial.BestFitness, gaParallel.BestFitness);
        Assert.Equal(gaSerial.Scores.ToArray(), gaParallel.Scores.ToArray());
        Assert.True(gaSerial.BestFitness < 0.05);

        // IslandModel inherits problem-aware operators automatically via its GeneticAlgorithm islands
        var pIslands = new MemeticVecProblem(1.5f);
        var islands = new IslandModel<OpVec>(pIslands,
            new IslandOptions { Count = 2, MigrationInterval = 4, Seed = 17, Parallel = false },
            o => o with { PopulationSize = 20 });
        islands.Run(10);
        Assert.True(pIslands.MutationCalls > 0);
        Assert.True(pIslands.CrossoverCalls > 0);
    }

    [Fact]
    public void Problem_mutation_with_Replace_true_replaces_genome_mutation()
    {
        var ga = new GeneticAlgorithm<OpVec>(new ReplaceMutationProblem(2.25f), o => o with
        {
            PopulationSize = 20, EliteCount = 0, Seed = 3, Parallel = false,
            MutationRate = Rate.Fixed(1.0f), // would heavily randomize if genome Mutate still ran
        });
        ga.Step();

        // Every bred individual should have been snapped cleanly to 2.25f by Replace = true
        Assert.Equal(0.0, ga.BestFitness, precision: 10);
        for (int i = 0; i < ga.PopulationSize; i++)
            Assert.Equal(0.0, ga.GetFitness(i), precision: 10);
    }

    [Fact]
    public void Problem_mutation_and_crossover_work_in_Nsga2_and_MapElites_and_allocate_nothing()
    {
        var pQd = new ProblemOpQd(1.0f);
        var qd = new MapElites<OpVec>(pQd, new MapElitesOptions
        {
            BatchSize = 24, InitialPopulationSize = 48, Seed = 5, Parallel = false,
        });
        qd.Run(3);
        long b1 = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 10; i++) qd.Step();
        long a1 = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal(0, a1 - b1);
        Assert.True(pQd.MutationCalls > 0);
        Assert.True(pQd.CrossoverCalls > 0);

        var pMo = new ProblemOpNsga();
        var nsga = new Nsga2<OpVec>(pMo, new Nsga2Options { PopulationSize = 24, Seed = 5, Parallel = false });
        nsga.Run(3);
        long b2 = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 10; i++) nsga.Step();
        long a2 = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal(0, a2 - b2);
        Assert.True(pMo.MutationCalls > 0);
        Assert.True(pMo.CrossoverCalls > 0);

        // Zero allocations in GeneticAlgorithm too
        var pGa = new MemeticVecProblem(1.5f);
        var ga = new GeneticAlgorithm<OpVec>(pGa, o => o with { PopulationSize = 32, Seed = 5, Parallel = false });
        ga.Run(3);
        long b3 = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 10; i++) ga.Step();
        long a3 = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal(0, a3 - b3);
    }

    [Fact]
    public void Runtime_sized_memetic_two_opt_improves_TSP_and_is_parallel_deterministic()
    {
        const int n = 30;
        var xs = new double[n];
        var ys = new double[n];
        for (int i = 0; i < n; i++)
        {
            double a = Math.Tau * i / n;
            xs[i] = Math.Cos(a);
            ys[i] = Math.Sin(a);
        }

        var plain = new GeneticAlgorithm<SizedOpTour>(new TwoOptTspProblem(xs, ys, enableTwoOpt: false), o => o with { PopulationSize = 40, Seed = 9, Parallel = false });
        var memeticSerial = new GeneticAlgorithm<SizedOpTour>(new TwoOptTspProblem(xs, ys, enableTwoOpt: true), o => o with { PopulationSize = 40, Seed = 9, Parallel = false });
        var memeticParallel = new GeneticAlgorithm<SizedOpTour>(new TwoOptTspProblem(xs, ys, enableTwoOpt: true), o => o with { PopulationSize = 40, Seed = 9, Parallel = true });

        plain.Run(35);
        memeticSerial.Run(35);
        memeticParallel.Run(35);

        Assert.Equal(memeticSerial.BestFitness, memeticParallel.BestFitness);
        Assert.Equal(memeticSerial.Best.Order.ToArray(), memeticParallel.Best.Order.ToArray());
        Assert.True(memeticSerial.BestFitness < plain.BestFitness, $"Expected 2-opt ({memeticSerial.BestFitness}) to beat plain ({plain.BestFitness})");
    }

    private const string GenomeDecl = "[Genome] public readonly ref partial struct G { [Gene] public partial ref float X { get; } } ";

    [Theory]
    [InlineData("GA035", "[Fitness] public double F(G g) => g.X; [Mutation] public double M(G g) => 0;")]
    [InlineData("GA035", "[Fitness] public double F(G g) => g.X; [Mutation] public static void M(G g) { }")]
    [InlineData("GA035", "[Fitness] public double F(G g) => g.X; [Crossover] public void C(G a, G b) { }")]
    [InlineData("GA035", "[Fitness] public double F(G g) => g.X; [Crossover] public int C(G a, G b, G c) => 0;")]
    [InlineData("GA037", "[Fitness] public double F(G g) => g.X; [Mutation] public void M1(G g) { } [Mutation] public void M2(G g) { }")]
    [InlineData("GA037", "[Fitness] public double F(G g) => g.X; [Crossover] public void C1(G a, G b, G c) { } [Crossover] public void C2(G a, G b, G c) { }")]
    public void Invalid_problem_operators_report_diagnostics(string expectedId, string members)
    {
        var result = GeneratorTests.Run(GenomeDecl + "[Problem] public sealed partial class P { " + members + " }");
        Assert.Equal(expectedId, Assert.Single(result.GeneratorDiagnostics, d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).Id);
        Assert.Empty(result.CompilationErrors);
    }

    [Fact]
    public void Problem_mutation_or_crossover_on_genome_reports_GA038()
    {
        var r1 = GeneratorTests.Run("[Genome] public readonly ref partial struct G { [Gene] public partial ref float X { get; } [Mutation] public void M(G g) { } }");
        Assert.Equal("GA038", Assert.Single(r1.GeneratorDiagnostics, d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).Id);

        var r2 = GeneratorTests.Run("[Genome] public readonly ref partial struct G { [Gene] public partial ref float X { get; } [Crossover] public void C(G a, G b, G c) { } }");
        Assert.Equal("GA038", Assert.Single(r2.GeneratorDiagnostics, d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).Id);
    }
}
