namespace GA.Tests;

// ---- Multi-objective benchmark genomes & problems -------------------------------------------

[Genome]
public readonly ref partial struct ZdtGenome
{
    [Gene(Length = 30), Domain(0, 1), SbxCrossover(15), PolynomialMutation(20)]
    public partial Span<double> X { get; }
}

public readonly record struct BiObj(
    [Objective(Goal.Minimize)] double F1,
    [Objective(Goal.Minimize)] double F2);

[Problem]
public sealed partial class Zdt1Problem
{
    [Evaluate]
    public BiObj Evaluate(ZdtGenome g)
    {
        var x = g.X;
        double f1 = x[0];
        double sum = 0;
        for (int i = 1; i < x.Length; i++) sum += x[i];
        double gv = 1.0 + 9.0 * sum / (x.Length - 1);
        double f2 = gv * (1.0 - Math.Sqrt(f1 / gv));
        return new(f1, f2);
    }
}

[Problem]
public sealed partial class Zdt2Problem
{
    [Evaluate]
    public BiObj Evaluate(ZdtGenome g)
    {
        var x = g.X;
        double f1 = x[0];
        double sum = 0;
        for (int i = 1; i < x.Length; i++) sum += x[i];
        double gv = 1.0 + 9.0 * sum / (x.Length - 1);
        double ratio = f1 / gv;
        double f2 = gv * (1.0 - ratio * ratio);
        return new(f1, f2);
    }
}

[Problem]
public sealed partial class Zdt3Problem
{
    [Evaluate]
    public BiObj Evaluate(ZdtGenome g)
    {
        var x = g.X;
        double f1 = x[0];
        double sum = 0;
        for (int i = 1; i < x.Length; i++) sum += x[i];
        double gv = 1.0 + 9.0 * sum / (x.Length - 1);
        double ratio = f1 / gv;
        double f2 = gv * (1.0 - Math.Sqrt(ratio) - ratio * Math.Sin(10.0 * Math.PI * f1));
        return new(f1, f2);
    }
}

/// <summary>Deb's classic constrained 2-objective benchmark (CONSTR).</summary>
[Genome]
public readonly ref partial struct ConstrGenome
{
    [Gene, Domain(0.1, 1.0), SbxCrossover(15), PolynomialMutation(20)]
    public partial ref double X1 { get; }

    [Gene, Domain(0.0, 5.0), SbxCrossover(15), PolynomialMutation(20)]
    public partial ref double X2 { get; }
}

public readonly record struct ConstrResult(
    [Objective(Goal.Minimize)] double F1,
    [Objective(Goal.Minimize)] double F2,
    [Constraint] double G1,
    [Constraint] double G2);

[Problem]
public sealed partial class ConstrProblem
{
    [Evaluate]
    public ConstrResult Evaluate(ConstrGenome g)
    {
        double x1 = g.X1, x2 = g.X2;
        return new(
            F1: x1,
            F2: (1.0 + x2) / x1,
            G1: 6.0 - (x2 + 9.0 * x1), // satisfied when x2 + 9*x1 >= 6
            G2: 1.0 - (-x2 + 9.0 * x1)); // satisfied when -x2 + 9*x1 >= 1
    }
}

/// <summary>3-objective DTLZ2 (unit octant sphere: f1^2 + f2^2 + f3^2 = 1).</summary>
[Genome]
public readonly ref partial struct Dtlz2Genome
{
    [Gene(Length = 12), Domain(0, 1), SbxCrossover(15), PolynomialMutation(20)]
    public partial Span<double> X { get; }
}

public readonly record struct TriObj(
    [Objective(Goal.Minimize)] double F1,
    [Objective(Goal.Minimize)] double F2,
    [Objective(Goal.Minimize)] double F3);

[Problem]
public sealed partial class Dtlz2Problem
{
    [Evaluate]
    public TriObj Evaluate(Dtlz2Genome g)
    {
        var x = g.X;
        double gv = 0;
        for (int i = 2; i < x.Length; i++)
        {
            double d = x[i] - 0.5;
            gv += d * d;
        }
        double a = x[0] * (Math.PI * 0.5);
        double b = x[1] * (Math.PI * 0.5);
        double s = 1.0 + gv;
        return new(
            s * Math.Cos(a) * Math.Cos(b),
            s * Math.Cos(a) * Math.Sin(b),
            s * Math.Sin(a));
    }
}

/// <summary>Mixed goals (Minimize + Maximize), workspace, separate [Constraint], [Repair], and [Initialize].</summary>
public readonly record struct MixedObjResult(
    [Objective(Goal.Minimize)] int Cost,
    [Objective(Goal.Maximize)] float Utility,
    [Constraint] double OverBudget);

[Problem]
public sealed partial class MixedMultiProblem
{
    public int Calls;
    public int Repairs;
    public int Initialized;

    [Workspace] private static int[] Buffer() => new int[4];

    [Options]
    public GaOptions Defaults(GaOptions defaults) => defaults with { PopulationSize = 48, MaxGenerations = 120 };

    [Initialize]
    public void Seed(Counts g, int index)
    {
        Interlocked.Increment(ref Initialized);
        if (index == 0) g.X.Fill(2);
    }

    [Repair]
    public void KeepSmall(Counts g, int[] scratch)
    {
        Interlocked.Increment(ref Repairs);
        g.X.CopyTo(scratch);
        if (scratch[0] > 8) g.X[0] = 8;
    }

    [Evaluate]
    public MixedObjResult Evaluate(in Counts g, int[] scratch)
    {
        Interlocked.Increment(ref Calls);
        g.X.CopyTo(scratch);
        int cost = scratch[0] + scratch[1];
        float utility = scratch[2] * 2f + scratch[3] + scratch[0] * 0.5f;
        return new(cost, utility, cost - 12);
    }

    [Constraint]
    public double MinUtility(Counts g) => 4 - g.X[2];
}

/// <summary>Runtime-sized multi-objective problem.</summary>
[Problem]
public sealed partial class SizedMultiProblem(int length)
{
    [Shape] public Ones.Shape Shape() => new(length);

    [Evaluate]
    public BiObj Evaluate(Ones g)
    {
        double sum = 0, sq = 0;
        foreach (float v in g.Values)
        {
            sum += v;
            sq += (1.0 - v) * (1.0 - v);
        }
        return new(sum, sq);
    }
}

/// <summary>Never satisfiable multi-objective problem.</summary>
[Problem]
public sealed partial class ImpossibleMultiProblem
{
    public readonly record struct R([Objective(Goal.Minimize)] double A, [Objective(Goal.Maximize)] double B, [Constraint] double C);

    [Evaluate]
    public R Evaluate(Counts g) => new(g.X[0], g.X[1], 50 - g.Sum());
}

/// <summary>Single problem class implementing both IProblem&lt;Sphere&gt; and IMultiObjectiveProblem&lt;Counts&gt;.</summary>
[Problem]
public sealed partial class HybridSingleAndMultiProblem
{
    [Fitness(Goal.Minimize)]
    public float Single(Sphere g) => g.Value();

    [Evaluate]
    public BiObj Multi(Counts g) => new(g.X[0] + g.X[1], 20 - g.X[2] - g.X[3]);
}

// ---- Allocation regression tests ------------------------------------------------------------

[Collection("AllocationRegression")]
public class Nsga2AllocationTests
{
    [Fact]
    public void Serial_steps_do_not_allocate_biobjective_unconstrained()
    {
        var nsga = new Nsga2<ZdtGenome>(new Zdt1Problem(), new Nsga2Options
        {
            PopulationSize = 40,
            Seed = 42,
            Parallel = false,
        });

        nsga.Run(5);

        long before = GC.GetAllocatedBytesForCurrentThread();
        nsga.Run(25);
        _ = nsga.Hypervolume2D(1.1, 1.1);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [Fact]
    public void Serial_steps_do_not_allocate_biobjective_constrained_with_workspace_and_repair()
    {
        var nsga = new Nsga2<Counts>(new MixedMultiProblem(), new Nsga2Options
        {
            PopulationSize = 40,
            Seed = 42,
            Parallel = false,
        });

        nsga.Run(5);

        long before = GC.GetAllocatedBytesForCurrentThread();
        nsga.Run(25);
        _ = nsga.Hypervolume2D(20, 0);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [Fact]
    public void Serial_steps_do_not_allocate_triobjective()
    {
        var nsga = new Nsga2<Dtlz2Genome>(new Dtlz2Problem(), new Nsga2Options
        {
            PopulationSize = 40,
            Seed = 42,
            Parallel = false,
        });

        nsga.Run(5);

        long before = GC.GetAllocatedBytesForCurrentThread();
        nsga.Run(25);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }
}

// ---- Core unit, fuzz, determinism & convergence tests ---------------------------------------

public class Nsga2Tests
{
    private static void AssertSameState<TGenome>(Nsga2<TGenome> expected, Nsga2<TGenome> actual)
        where TGenome : IGenome<TGenome>, allows ref struct
    {
        Assert.Equal(expected.Generation, actual.Generation);
        Assert.Equal(expected.PopulationSize, actual.PopulationSize);
        Assert.Equal(expected.ObjectiveCount, actual.ObjectiveCount);
        Assert.Equal(expected.ParetoFrontCount, actual.ParetoFrontCount);
        Assert.Equal(expected.HasFeasible, actual.HasFeasible);
        Assert.Equal(expected.StagnantGenerations, actual.StagnantGenerations);
        Assert.Equal(expected.Ranks.ToArray(), actual.Ranks.ToArray());
        Assert.Equal(expected.CrowdingDistances.ToArray(), actual.CrowdingDistances.ToArray());
        Assert.Equal(expected.Violations.ToArray(), actual.Violations.ToArray());
        for (int i = 0; i < expected.PopulationSize; i++)
            Assert.Equal(expected.GetCanonicalScores(i).ToArray(), actual.GetCanonicalScores(i).ToArray());
    }

    /// <summary>Naive O(K^2) Deb constrained-domination reference oracle for verifying NonDominatedSorter.</summary>
    private static int[] ReferenceFrontRanks(double[] scores, double[] violations, int count, int m, bool constrained)
    {
        bool Dominates(int a, int b)
        {
            if (constrained)
            {
                double va = violations[a], vb = violations[b];
                if (va != vb) return va < vb;
                if (va > 0.0) return false;
            }
            bool strictlyBetter = false;
            for (int o = 0; o < m; o++)
            {
                double sa = scores[a * m + o], sb = scores[b * m + o];
                if (sa < sb) return false;
                if (sa > sb) strictlyBetter = true;
            }
            return strictlyBetter;
        }

        int[] rank = new int[count];
        Array.Fill(rank, -1);
        int assigned = 0;
        int currentRank = 0;
        while (assigned < count)
        {
            var front = new List<int>();
            for (int i = 0; i < count; i++)
            {
                if (rank[i] != -1) continue;
                bool dominated = false;
                for (int j = 0; j < count; j++)
                {
                    if (i == j || rank[j] != -1) continue;
                    if (Dominates(j, i)) { dominated = true; break; }
                }
                if (!dominated) front.Add(i);
            }
            foreach (int i in front) rank[i] = currentRank;
            assigned += front.Count;
            currentRank++;
        }
        return rank;
    }

    [Theory]
    [InlineData(2, false)]
    [InlineData(2, true)]
    [InlineData(3, false)]
    [InlineData(3, true)]
    [InlineData(4, false)]
    [InlineData(4, true)]
    public void NonDominatedSorter_matches_reference_oracle_on_random_and_degenerate_inputs(int objectives, bool constrained)
    {
        var rng = new Random(1000 + objectives * 17 + (constrained ? 1 : 0));
        var sorter = new NonDominatedSorter(120, objectives);

        for (int trial = 0; trial < 40; trial++)
        {
            int count = rng.Next(2, 65);
            int target = trial % 3 == 0 ? count : rng.Next(1, count + 1);
            var scores = new double[count * objectives];
            var violations = new double[count];

            // Mix continuous values, small discrete ties/duplicates, and occasional -Infinity / +Infinity.
            bool discreteTies = trial % 2 == 0;
            for (int i = 0; i < count; i++)
            {
                for (int o = 0; o < objectives; o++)
                {
                    int pick = rng.Next(20);
                    scores[i * objectives + o] = pick == 0
                        ? double.NegativeInfinity
                        : discreteTies ? rng.Next(-3, 4) : rng.NextDouble() * 10.0 - 5.0;
                }
                if (constrained)
                {
                    int vPick = rng.Next(6);
                    violations[i] = vPick switch
                    {
                        0 or 1 or 2 => 0.0,
                        3 => 1.5,
                        4 => double.PositiveInfinity,
                        _ => rng.Next(1, 5) * 0.5,
                    };
                }
            }

            // Force exact duplicates on every trial.
            if (count >= 4)
            {
                Array.Copy(scores, 0, scores, objectives, objectives);
                violations[1] = violations[0];
            }

            int[] expectedRanks = ReferenceFrontRanks(scores, violations, count, objectives, constrained);
            int frontCount = sorter.Sort(scores, violations, count, target, constrained, out int feasibleCount);

            int expectedFeasible = constrained ? violations.Count(v => v == 0.0) : count;
            Assert.Equal(expectedFeasible, feasibleCount);

            int totalPlaced = 0;
            var seen = new HashSet<int>();
            for (int f = 0; f < frontCount; f++)
            {
                var front = sorter.GetFront(f);
                Assert.True(front.Length > 0);
                foreach (int idx in front)
                {
                    Assert.True(seen.Add(idx));
                    Assert.Equal(f, expectedRanks[idx]);
                }
                // Entire front f must match the reference oracle's front f.
                int expectedFrontLen = expectedRanks.Count(r => r == f);
                Assert.Equal(expectedFrontLen, front.Length);
                totalPlaced += front.Length;
            }
            Assert.True(totalPlaced >= target);
        }
    }

    [Fact]
    public void Crowding_distance_computes_exact_values_and_handles_degeneracies()
    {
        var sorter = new NonDominatedSorter(10, 2);
        // 4 points on a line: (0, 10), (2, 7), (6, 3), (10, 0)
        double[] scores = [0, 10, 2, 7, 6, 3, 10, 0];
        double[] crowding = new double[4];
        int[] front = [0, 1, 2, 3];

        sorter.ComputeCrowdingDistance(front, scores, crowding);

        Assert.Equal(double.PositiveInfinity, crowding[0]);
        Assert.Equal(double.PositiveInfinity, crowding[3]);
        // Point 1 (2,7): obj0 = (6-0)/10 = 0.6, obj1 = (10-3)/10 = 0.7 -> 1.3
        Assert.Equal(1.3, crowding[1], 12);
        // Point 2 (6,3): obj0 = (10-2)/10 = 0.8, obj1 = (7-0)/10 = 0.7 -> 1.5
        Assert.Equal(1.5, crowding[2], 12);

        // Degenerate identical objectives + -Infinity must never produce NaN.
        double[] degenerate = [double.NegativeInfinity, 5, 5, 5, 5, 5, 5, 5];
        sorter.ComputeCrowdingDistance(front, degenerate, crowding);
        foreach (double c in crowding) Assert.False(double.IsNaN(c));
    }

    [Fact]
    public void Parallel_serial_and_stepped_runs_are_bit_identical_for_biobjective_constrained_and_triobjective()
    {
        // 2-objective unconstrained (ZDT1)
        var s2 = new Nsga2<ZdtGenome>(new Zdt1Problem(), new Nsga2Options { PopulationSize = 40, Seed = 123, Parallel = false });
        var p2 = new Nsga2<ZdtGenome>(new Zdt1Problem(), new Nsga2Options { PopulationSize = 40, Seed = 123, Parallel = true });
        var t2 = new Nsga2<ZdtGenome>(new Zdt1Problem(), new Nsga2Options { PopulationSize = 40, Seed = 123, Parallel = true });
        s2.Run(25);
        p2.Run(25);
        for (int g = 0; g < 25; g++) t2.Step();
        AssertSameState(s2, p2);
        AssertSameState(s2, t2);
        for (int i = 0; i < s2.PopulationSize; i++)
        {
            Assert.Equal(s2[i].X.ToArray(), p2[i].X.ToArray());
            Assert.Equal(s2[i].X.ToArray(), t2[i].X.ToArray());
        }

        // 2-objective constrained (CONSTR)
        var sc = new Nsga2<ConstrGenome>(new ConstrProblem(), new Nsga2Options { PopulationSize = 40, Seed = 456, Parallel = false });
        var pc = new Nsga2<ConstrGenome>(new ConstrProblem(), new Nsga2Options { PopulationSize = 40, Seed = 456, Parallel = true });
        sc.Run(25);
        pc.Run(25);
        AssertSameState(sc, pc);

        // 3-objective (DTLZ2)
        var s3 = new Nsga2<Dtlz2Genome>(new Dtlz2Problem(), new Nsga2Options { PopulationSize = 40, Seed = 789, Parallel = false });
        var p3 = new Nsga2<Dtlz2Genome>(new Dtlz2Problem(), new Nsga2Options { PopulationSize = 40, Seed = 789, Parallel = true });
        s3.Run(25);
        p3.Run(25);
        AssertSameState(s3, p3);
    }

    [Fact]
    public void Converges_on_ZDT1_convex_Pareto_front()
    {
        var nsga = new Nsga2<ZdtGenome>(new Zdt1Problem(), new Nsga2Options
        {
            PopulationSize = 100,
            Seed = 7,
            Parallel = false,
        });

        double hvInitial = nsga.Hypervolume2D(1.1, 1.1);
        nsga.Run(250);
        double hvFinal = nsga.Hypervolume2D(1.1, 1.1);

        // True Pareto front HV relative to (1.1, 1.1) is 1.21 - 1/3 = 0.87667.
        Assert.True(hvFinal > hvInitial);
        Assert.True(hvFinal > 0.85, $"Expected ZDT1 HV > 0.85, got {hvFinal:F4}.");
        Assert.Equal(100, nsga.ParetoFrontCount);

        // Front 0 is ordered by minimized F1 ascending -> F2 descending.
        double f1Min = nsga.GetObjective(0, 0);
        double f1Max = nsga.GetObjective(nsga.ParetoFrontCount - 1, 0);
        Assert.True(f1Min < 0.02, $"Expected F1 min near 0, got {f1Min}.");
        Assert.True(f1Max > 0.98, $"Expected F1 max near 1, got {f1Max}.");

        double errorSum = 0;
        for (int i = 0; i < nsga.ParetoFrontCount; i++)
        {
            double f1 = nsga.GetObjective(i, 0);
            double f2 = nsga.GetObjective(i, 1);
            errorSum += Math.Abs(f2 - (1.0 - Math.Sqrt(f1)));
            if (i > 0) Assert.True(f1 >= nsga.GetObjective(i - 1, 0));
        }
        Assert.True(errorSum / nsga.ParetoFrontCount < 0.02, $"Mean error from ZDT1 curve was {errorSum / nsga.ParetoFrontCount:F4}.");
    }

    [Fact]
    public void Converges_on_ZDT2_nonconvex_and_ZDT3_disconnected_fronts()
    {
        var zdt2 = new Nsga2<ZdtGenome>(new Zdt2Problem(), new Nsga2Options { PopulationSize = 100, Seed = 11, Parallel = false });
        zdt2.Run(250);
        double hv2 = zdt2.Hypervolume2D(1.1, 1.1);
        // True ZDT2 HV relative to (1.1, 1.1) is 1.21 - 2/3 = 0.54333.
        Assert.True(hv2 > 0.51, $"Expected ZDT2 HV > 0.51, got {hv2:F4}.");

        var zdt3 = new Nsga2<ZdtGenome>(new Zdt3Problem(), new Nsga2Options { PopulationSize = 100, Seed = 13, Parallel = false });
        zdt3.Run(250);
        double hv3 = zdt3.Hypervolume2D(1.1, 1.1);
        Assert.True(hv3 > 1.0, $"Expected ZDT3 HV > 1.0, got {hv3:F4}.");
        // ZDT3 has negative F2 values on its rightmost disconnected segment.
        double minF2 = Enumerable.Range(0, zdt3.ParetoFrontCount).Min(i => zdt3.GetObjective(i, 1));
        Assert.True(minF2 < -0.5, $"Expected ZDT3 to reach lower disconnected segment (F2 < -0.5), got {minF2:F4}.");
    }

    [Fact]
    public void Converges_on_constrained_CONSTR_benchmark()
    {
        var nsga = new Nsga2<ConstrGenome>(new ConstrProblem(), new Nsga2Options
        {
            PopulationSize = 80,
            Seed = 19,
            Parallel = false,
        });

        nsga.Run(150);

        Assert.True(nsga.HasFeasible);
        Assert.True(nsga.ParetoFrontCount >= 40);

        // Analytical CONSTR Pareto front spans x1 in [0.3889, 1.0] (where 9*x1 + 5 >= 6 and 9*x1 - 5 >= 1 -> x1 >= 7/18 ~ 0.389).
        double minF1 = nsga.GetObjective(0, 0);
        double maxF1 = nsga.GetObjective(nsga.ParetoFrontCount - 1, 0);
        Assert.InRange(minF1, 0.38, 0.45);
        Assert.InRange(maxF1, 0.95, 1.0);

        for (int i = 0; i < nsga.ParetoFrontCount; i++)
        {
            Assert.Equal(0.0, nsga.GetViolation(i));
            double x1 = nsga[i].X1, x2 = nsga[i].X2;
            Assert.True(x2 + 9.0 * x1 >= 6.0 - 1e-9);
            Assert.True(-x2 + 9.0 * x1 >= 1.0 - 1e-9);
        }
    }

    [Fact]
    public void Converges_on_3_objective_DTLZ2_sphere()
    {
        var nsga = new Nsga2<Dtlz2Genome>(new Dtlz2Problem(), new Nsga2Options
        {
            PopulationSize = 100,
            Seed = 23,
            Parallel = false,
        });

        nsga.Run(150);

        Assert.True(nsga.ParetoFrontCount >= 50);
        var radii = new double[nsga.ParetoFrontCount];
        double maxF1 = 0, maxF2 = 0, maxF3 = 0;
        for (int i = 0; i < nsga.ParetoFrontCount; i++)
        {
            double f1 = nsga.GetObjective(i, 0);
            double f2 = nsga.GetObjective(i, 1);
            double f3 = nsga.GetObjective(i, 2);
            radii[i] = Math.Sqrt(f1 * f1 + f2 * f2 + f3 * f3);
            if (f1 > maxF1) maxF1 = f1;
            if (f2 > maxF2) maxF2 = f2;
            if (f3 > maxF3) maxF3 = f3;
        }
        Array.Sort(radii);
        double medianRadius = radii[radii.Length / 2];
        Assert.InRange(medianRadius, 0.98, 1.12);
        Assert.True(maxF1 > 0.85 && maxF2 > 0.85 && maxF3 > 0.85, $"Expected spread on all 3 axes, got ({maxF1:F2}, {maxF2:F2}, {maxF3:F2}).");
        Assert.Throws<InvalidOperationException>(() => nsga.Hypervolume2D(2, 2));
    }

    [Fact]
    public void Mixed_goals_workspace_repair_initialize_options_and_separate_constraint_all_work()
    {
        var problem = new MixedMultiProblem();
        var nsga = new Nsga2<Counts>(problem, o => o with { Seed = 5, Parallel = false });

        Assert.Equal(48, nsga.PopulationSize); // from [Options]
        Assert.Equal(2, nsga.ObjectiveCount);
        Assert.Equal([Goal.Minimize, Goal.Maximize], nsga.Goals.ToArray());
        Assert.Equal(["Cost", "Utility"], nsga.ObjectiveNames.ToArray());
        Assert.Equal(48, problem.Initialized);
        Assert.Equal(48, problem.Repairs);
        Assert.Equal(48, problem.Calls);

        nsga.Run(40);

        Assert.Equal(48 + 40 * 48, problem.Repairs);
        Assert.Equal(48 + 40 * 48, problem.Calls);
        Assert.True(nsga.HasFeasible);

        var front = nsga.SnapshotParetoFront();
        Assert.Equal(nsga.ParetoFrontCount, front.Length);
        foreach (var sol in front)
        {
            Assert.True(sol.IsFeasible);
            Assert.Equal(0, sol.Rank);
            Assert.True(sol.Genome.X[0] <= 8); // repair held
            Assert.True(sol.Genome.X[0] + sol.Genome.X[1] <= 12); // OverBudget <= 0
            Assert.True(sol.Genome.X[2] >= 4); // separate [Constraint] MinUtility <= 0
        }

        // Verify natural objective values match un-negated evaluation
        Span<double> objBuf = stackalloc double[2];
        nsga.GetObjectives(0, objBuf);
        Assert.Equal(front[0].Objectives[0], objBuf[0]);
        Assert.Equal(front[0].Objectives[1], objBuf[1]);
        Assert.Equal(nsga.GetObjective(0, 0), objBuf[0]);
        Assert.Equal(nsga.GetObjective(0, 1), objBuf[1]);
    }

    [Fact]
    public void Runtime_sized_impossible_constraints_and_hybrid_problem_work()
    {
        // Runtime-sized genome
        var sized = new Nsga2<Ones>(new SizedMultiProblem(8), new Nsga2Options { PopulationSize = 30, Seed = 3, Parallel = false });
        Assert.Equal(8, sized[0].Values.Length);
        sized.Run(30);
        Assert.True(sized.ParetoFrontCount >= 5);
        Assert.True(sized.Hypervolume2D(9, 9) > 40);

        // Impossible constraints: HasFeasible == false, Hypervolume2D == 0, ranks minimize violation
        var impossible = new Nsga2<Counts>(new ImpossibleMultiProblem(), new Nsga2Options { PopulationSize = 30, Seed = 3, Parallel = false });
        impossible.Run(40);
        Assert.False(impossible.HasFeasible);
        Assert.Equal(0.0, impossible.Hypervolume2D(100, -100));
        Assert.Equal(10.0, impossible.GetViolation(0)); // max sum is 40, target is 50 -> min violation 10

        // Hybrid single + multi problem on one class
        var hybrid = new HybridSingleAndMultiProblem();
        var ga = new GeneticAlgorithm<Sphere>(hybrid, o => o with { PopulationSize = 20, Seed = 1, Parallel = false });
        ga.Run(20);
        Assert.True(ga.BestFitness < 20);
        var mo = new Nsga2<Counts>(hybrid, new Nsga2Options { PopulationSize = 20, Seed = 1, Parallel = false });
        mo.Run(20);
        Assert.True(mo.ParetoFrontCount >= 2);
    }

    [Fact]
    public void Inject_Replace_events_stop_reasons_and_snapshot_immutability_work()
    {
        var nsga = new Nsga2<ConstrGenome>(new ConstrProblem(), new Nsga2Options { PopulationSize = 24, Seed = 2, Parallel = false });
        var snapBefore = nsga.Snapshot(0);
        double origF1 = snapBefore.Objectives[0];

        // Inject exact feasible corner solution (x1 = 1.0, x2 = 0.0 -> F1 = 1.0, F2 = 1.0, feasible)
        var store = PopulationStorage.For<ConstrGenome>(1);
        store.View<ConstrGenome>(0).X1 = 1.0;
        store.View<ConstrGenome>(0).X2 = 0.0;
        nsga.Inject(store.View<ConstrGenome>(0), count: 2);
        Assert.True(nsga.HasFeasible);
        bool foundCorner = Enumerable.Range(0, nsga.ParetoFrontCount)
            .Any(i => nsga.GetObjective(i, 0) == 1.0 && nsga.GetObjective(i, 1) == 1.0);
        Assert.True(foundCorner);

        // Replace
        store.View<ConstrGenome>(0).X1 = 0.8;
        store.View<ConstrGenome>(0).X2 = 0.0;
        nsga.Replace(nsga.PopulationSize - 1, store.View<ConstrGenome>(0));
        Assert.Contains(Enumerable.Range(0, nsga.PopulationSize), i => nsga.GetObjective(i, 0) == 0.8);

        // Events & stop reasons
        int completed = 0;
        nsga.GenerationCompleted += _ => completed++;
        Assert.Equal(StopReason.MaxGenerations, nsga.Run(15));
        Assert.Equal(15, completed);
        Assert.Equal(15, nsga.Generation);
        Assert.Equal(origF1, snapBefore.Objectives[0]); // snapshot did not mutate

        Assert.Equal(StopReason.Condition, nsga.Run(100, n => n.Generation >= 18));
        Assert.Equal(18, nsga.Generation);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Equal(StopReason.Canceled, nsga.Run(100, cts.Token));
        Assert.Equal(18, nsga.Generation);

        var timed = new Nsga2<ConstrGenome>(new ConstrProblem(), new Nsga2Options
        {
            PopulationSize = 20,
            MaxDuration = TimeSpan.FromTicks(1),
            Seed = 2,
            Parallel = false,
        });
        Assert.Equal(StopReason.MaxDuration, timed.Run(10_000));
    }

    private sealed class BadObjectiveCountProblem : IMultiObjectiveProblem<Sphere>
    {
        public int ObjectiveCount => 1;
        public ReadOnlySpan<Goal> Goals => [Goal.Minimize];
        public void Evaluate(PopulationStorage population, Span<double> scores, int start, int end) { }
    }

    private sealed class MismatchedGoalsProblem : IMultiObjectiveProblem<Sphere>
    {
        public int ObjectiveCount => 2;
        public ReadOnlySpan<Goal> Goals => [Goal.Minimize];
        public void Evaluate(PopulationStorage population, Span<double> scores, int start, int end) { }
    }

    [Fact]
    public void Invalid_options_and_arguments_throw()
    {
        var p = new ConstrProblem();
        Assert.Throws<ArgumentNullException>(() => new Nsga2<ConstrGenome>(null!));
        Assert.Throws<ArgumentNullException>(() => new Nsga2<ConstrGenome>(p, configure: null!));
        Assert.Throws<ArgumentException>(() => new Nsga2<ConstrGenome>(p, _ => null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Nsga2<Sphere>(new BadObjectiveCountProblem()));
        Assert.Throws<ArgumentException>(() => new Nsga2<Sphere>(new MismatchedGoalsProblem()));

        Assert.Throws<ArgumentOutOfRangeException>(() => new Nsga2<ConstrGenome>(p, new Nsga2Options { PopulationSize = 1 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Nsga2<ConstrGenome>(p, new Nsga2Options { CrossoverRate = -0.1f }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Nsga2<ConstrGenome>(p, new Nsga2Options { CrossoverRate = 1.1f }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Nsga2<ConstrGenome>(p, new Nsga2Options { MaxGenerations = -1 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Nsga2<ConstrGenome>(p, new Nsga2Options { MaxDuration = TimeSpan.Zero }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Nsga2<ConstrGenome>(p, new Nsga2Options { MaxDegreeOfParallelism = 0 }));

        var nsga = new Nsga2<ConstrGenome>(p, new Nsga2Options { PopulationSize = 10, Seed = 1, Parallel = false });
        Assert.Throws<ArgumentOutOfRangeException>(() => nsga.GetObjective(-1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => nsga.GetObjective(0, 2));
        Assert.Throws<ArgumentException>(() => nsga.GetObjectives(0, new double[1]));
        Assert.Throws<ArgumentOutOfRangeException>(() => nsga.Hypervolume2D(double.NaN, 1));
    }

    // ---- Source generator & diagnostics tests -----------------------------------------------

    private const string SimpleGenome = "[Genome] public readonly ref partial struct G { [Gene] public partial ref float X { get; } } ";

    [Theory]
    [InlineData("GA052", "public record struct R([Objective] double A);", "[Evaluate] public R E(G g) => default;")]
    [InlineData("GA052", "public record struct R([Fitness] double A, [Objective] double B, [Objective] double C);", "[Evaluate] public R E(G g) => default;")]
    [InlineData("GA052", "public record struct R([Objective, Constraint] double A, [Objective] double B);", "[Evaluate] public R E(G g) => default;")]
    [InlineData("GA052", "public record struct R([Objective] string A, [Objective] double B);", "[Evaluate] public R E(G g) => default;")]
    [InlineData("GA052", "public struct R { [Objective] public static double A; [Objective] public double B; }", "[Evaluate] public R E(G g) => default;")]
    [InlineData("GA052", "public struct R { [Objective] private double A; [Objective] public double B; }", "[Evaluate] public R E(G g) => default;")]
    [InlineData("GA052", "public struct R([Objective] double a, double b) { [Objective] public double X => a; [Objective] public double Y => b; }", "[Evaluate] public R E(G g) => default;")]
    [InlineData("GA015", "public record struct R([Objective] double A, [Objective] double B);", "[Evaluate] public R E(G g) => default; [Fitness] public double F(G g) => 0;")]
    [InlineData("GA052", "", "[Fitness] public double F(G g) => 0; [Objective] public double Bad => 0;")]
    public void Invalid_multi_objective_declarations_report_diagnostics(string id, string types, string members)
    {
        var result = GeneratorTests.Run(SimpleGenome + types + " [Problem] public sealed partial class P { " + members + " }");
        Assert.Equal(id, Assert.Single(result.GeneratorDiagnostics, d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).Id);
        Assert.Empty(result.CompilationErrors);
    }

    [Fact]
    public void Keyword_objective_members_and_ref_struct_result_compile_cleanly_without_warnings()
    {
        var result = GeneratorTests.Run("#nullable enable\n" + SimpleGenome + """
            public readonly ref struct R(int a, float b, double c)
            {
                [Objective(Goal.Minimize)] public int @class { get; } = a;
                [Objective(Goal.Maximize)] public float @event { get; } = b;
                [Constraint] public double @in { get; } = c;
            }
            [Problem] public sealed partial class P
            {
                [Evaluate] public R E(ref readonly G g) => new(1, g.X, -1);
            }
            """);
        Assert.Empty(result.GeneratorDiagnostics);
        Assert.Empty(result.CompilationErrors);
        Assert.Empty(result.CompilationWarnings);
        string src = result.Sources.Single(s => s.Contains("partial class P"));
        Assert.Contains("IMultiObjectiveProblem<", src);
        Assert.Contains("\"class\", \"event\"", src);
        Assert.Contains("-(double)result.@class", src);
    }
}
