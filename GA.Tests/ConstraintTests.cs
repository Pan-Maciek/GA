namespace GA.Tests;

public class ConstraintTests
{
    [Fact]
    public void Constraints_steer_the_search_to_the_best_feasible_genome()
    {
        var ga = new GeneticAlgorithm<Counts>(new CappedSum(), o => o with { Seed = 1, MaxGenerations = 200 });
        ga.Run();
        Assert.True(ga.BestIsFeasible);
        Assert.Equal(0, ga.BestViolation);
        Assert.Equal(10, ga.BestFitness);
        Assert.True(ga.Best.X[0] >= 3);
    }

    [Fact]
    public void Feasible_genomes_rank_above_fitter_infeasible_ones()
    {
        var ga = new GeneticAlgorithm<Counts>(new CappedSum(), o => o with { Seed = 2, PopulationSize = 300 });
        int feasible = 0;
        for (int i = 0; i < ga.PopulationSize; i++)
            if (ga.GetViolation(i) == 0) feasible++;
        Assert.InRange(feasible, 1, ga.PopulationSize - 1); // the initial population mixes both
        Assert.True(ga.BestIsFeasible);
        for (int i = 0; i < ga.PopulationSize; i++)
            if (ga.GetViolation(i) == 0) Assert.True(ga.BestFitness >= ga.GetFitness(i));
    }

    [Fact]
    public void Violations_are_summed_and_negative_values_count_as_satisfied()
    {
        var problem = (IProblem<Counts>)new CappedSum();
        Assert.True(problem.HasConstraints);
        var storage = PopulationStorage.For<Counts>(2);
        int[] a = [1, 5, 5, 5], b = [3, 0, 0, 0];
        a.CopyTo(storage.View<Counts>(0).X);
        b.CopyTo(storage.View<Counts>(1).X);
        var violations = new double[2];
        problem.EvaluateConstraints(storage, violations, 0, 2);
        Assert.Equal([(16 - 10) + (3 - 1), 0], violations); // b: -7 and 0 are both satisfied
    }

    [Fact]
    public void Infeasible_problems_minimise_violation_and_nan_counts_as_infinite()
    {
        var problem = (IProblem<Counts>)new Impossible();
        var storage = PopulationStorage.For<Counts>(1);
        int[] nan = [0, 7, 0, 0];
        nan.CopyTo(storage.View<Counts>(0).X);
        var violations = new double[1];
        problem.EvaluateConstraints(storage, violations, 0, 1);
        Assert.Equal(double.PositiveInfinity, violations[0]);

        var ga = new GeneticAlgorithm<Counts>(new Impossible(), o => o with { Seed = 3, MaxGenerations = 200 });
        ga.Run();
        Assert.False(ga.BestIsFeasible);
        Assert.Equal(10, ga.BestViolation); // 50 - 40: every gene at its maximum
    }

    [Fact]
    public void Repair_runs_on_every_new_genome_and_is_inherited()
    {
        var problem = new RepairedSum();
        var ga = new GeneticAlgorithm<Counts>(problem, o => o with { Seed = 4, PopulationSize = 100, EliteCount = 2, MaxGenerations = 30 });
        ga.Run();
        Assert.Equal(100 + 30 * 98, problem.Repairs); // initial population, then every bred child (not the elite)
        for (int i = 0; i < ga.PopulationSize; i++) Assert.True(ga[i].Sum() <= 10);
        Assert.Equal(10, ga.BestFitness);
    }

    [Fact]
    public void Repair_without_rng_is_supported()
    {
        var ga = new GeneticAlgorithm<Counts>(new EvenRepair(), o => o with { Seed = 5, MaxGenerations = 20 });
        ga.Run();
        for (int i = 0; i < ga.PopulationSize; i++)
            foreach (var x in ga[i].X) Assert.Equal(0, x % 2);
        Assert.Equal(40, ga.BestFitness);
    }

    [Fact]
    public void Repair_is_deterministic_whether_parallel_or_not()
    {
        static int[] Run(bool parallel)
        {
            var ga = new GeneticAlgorithm<Counts>(new RepairedSum(), o => o with { Seed = 6, PopulationSize = 300, Parallel = parallel, MaxGenerations = 10 });
            ga.Run();
            var all = new List<int>();
            for (int i = 0; i < ga.PopulationSize; i++) all.AddRange(ga[i].X.ToArray());
            return [.. all];
        }
        Assert.Equal(Run(false), Run(true));
    }

    [Fact]
    public void Unconstrained_problems_report_every_genome_as_feasible()
    {
        var ga = GeneticAlgorithm.Create<Sphere>(o => o with { Seed = 7, MaxGenerations = 5 });
        ga.Run();
        Assert.True(ga.BestIsFeasible);
        Assert.All(ga.Violations.ToArray(), v => Assert.Equal(0, v));
    }
}
