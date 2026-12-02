namespace GA.Tests;

public class BestAndDurationTests
{
    private static GaOptions Wild => new()
    {
        PopulationSize = 30, EliteCount = 0, Seed = 5, Parallel = false, Selection = Selection.Tournament(1), MutationRate = Rate.Fixed(1f),
    };

    [Fact]
    public void Best_never_regresses_without_elitism()
    {
        var ga = GeneticAlgorithm.Create<Sphere>(Wild);
        double previous = ga.BestFitness;
        bool currentRegressed = false;
        for (int i = 0; i < 200; i++)
        {
            ga.Step();
            Assert.True(ga.BestFitness <= previous, $"generation {ga.Generation}: {ga.BestFitness} > {previous}");
            if (ga.GetFitness(ga.BestIndex) > previous) currentRegressed = true; // BestIndex is only this generation's best
            previous = ga.BestFitness;
        }
        Assert.True(currentRegressed, "the test never exercised a generation worse than the best so far");
    }

    [Fact]
    public void Stagnant_generations_count_since_the_last_improvement()
    {
        var ga = GeneticAlgorithm.Create<Sphere>(Wild);
        Assert.Equal(0, ga.StagnantGenerations);
        int expected = 0, longest = 0, improvements = 0;
        double best = ga.BestFitness;
        for (int i = 0; i < 200; i++)
        {
            ga.Step();
            if (ga.BestFitness < best) { expected = 0; improvements++; }
            else expected++;
            best = ga.BestFitness;
            longest = Math.Max(longest, expected);
            Assert.Equal(expected, ga.StagnantGenerations);
        }
        Assert.True(improvements > 0 && longest > 1, "the test needs both improvements and stagnation");

        var stopped = GeneticAlgorithm.Create<Sphere>(Wild);
        stopped.Run(100_000, g => g.StagnantGenerations >= 5);
        Assert.Equal(5, stopped.StagnantGenerations);
    }

    [Fact]
    public void Best_matches_a_reevaluation_of_its_genes()
    {
        var ga = GeneticAlgorithm.Create<Sphere>(Wild);
        for (int i = 0; i < 50; i++)
        {
            ga.Step();
            Assert.Equal((double)ga.Best.Value(), ga.BestFitness);
            Assert.True(ga.BestIsFeasible);
            Assert.Equal(0, ga.BestViolation);
        }
    }

    [Fact]
    public void Best_survives_writes_to_the_population_and_a_snapshot_never_changes()
    {
        var ga = GeneticAlgorithm.Create<Sphere>(Wild with { Seed = 9 });
        ga.Run(10);
        var snapshot = ga.SnapshotBest();
        float[] genes = snapshot.Genome.X.ToArray();
        double fitness = snapshot.Fitness;
        Assert.Equal(ga.Best.X.ToArray(), genes);
        Assert.Equal(ga.BestFitness, fitness);
        Assert.True(snapshot.IsFeasible);

        ga[ga.BestIndex].X.Fill(0f); // writing into the population leaves the stored best alone
        Assert.Equal(genes, ga.Best.X.ToArray());

        ga.Run(300);
        Assert.True(ga.BestFitness < fitness);                 // the live view moved on...
        Assert.NotEqual(genes, ga.Best.X.ToArray());
        Assert.Equal(genes, snapshot.Genome.X.ToArray());      // ...the snapshot did not
        Assert.Equal(fitness, snapshot.Fitness);
        Assert.Equal((double)snapshot.Genome.Value(), snapshot.Fitness);
    }

    [Fact]
    public void Best_follows_the_feasibility_rules_and_never_regresses()
    {
        var ga = new GeneticAlgorithm<Counts>(new CappedSum(), new GaOptions { PopulationSize = 40, EliteCount = 0, Seed = 3, Parallel = false });
        double violation = ga.BestViolation, fitness = ga.BestFitness;
        for (int i = 0; i < 100; i++)
        {
            ga.Step();
            Assert.True(ga.BestViolation < violation || (ga.BestViolation == violation && ga.BestFitness >= fitness));
            (violation, fitness) = (ga.BestViolation, ga.BestFitness);
        }
        Assert.Equal(ga.BestViolation == 0, ga.BestIsFeasible);
        Assert.Equal(ga.BestViolation, ga.SnapshotBest().Violation);
    }

    [Fact]
    public void Elapsed_includes_the_constructor_and_grows_with_every_step()
    {
        var ga = GeneticAlgorithm.Create<Sphere>(o => o with { Seed = 1, Parallel = false });
        var created = ga.Elapsed;
        Assert.True(created > TimeSpan.Zero);
        ga.Step();
        Assert.True(ga.Elapsed > created);
    }

    [Fact]
    public void Max_duration_must_be_positive()
    {
        foreach (var bad in new[] { TimeSpan.Zero, TimeSpan.FromSeconds(-1) })
            Assert.Throws<ArgumentOutOfRangeException>("MaxDuration", () => GeneticAlgorithm.Create<Sphere>(o => o with { MaxDuration = bad }));
        Assert.Null(new GaOptions().MaxDuration);
    }

    [Fact]
    public void A_used_up_budget_stops_every_run_overload_but_not_step()
    {
        // One tick is gone before the constructor returns, so no timing assumption is needed.
        var ga = GeneticAlgorithm.Create<Sphere>(o => o with { Seed = 1, Parallel = false, MaxDuration = TimeSpan.FromTicks(1) });
        Assert.True(ga.Elapsed >= ga.Options.MaxDuration);
        ga.Run();
        ga.Run(1000);
        ga.Run(1000, _ => false);
        ga.Run(_ => false);
        Assert.Equal(0, ga.Generation);

        ga.Step();
        Assert.Equal(1, ga.Generation);
    }

    [Fact]
    public void Run_stops_at_the_budget_and_a_further_run_does_nothing()
    {
        var ga = GeneticAlgorithm.Create<Sphere>(o => o with { Seed = 1, Parallel = false, PopulationSize = 500, MaxDuration = TimeSpan.FromMilliseconds(30) });
        ga.Run(int.MaxValue);
        int generation = ga.Generation;
        Assert.True(generation < int.MaxValue);
        Assert.True(ga.Elapsed >= ga.Options.MaxDuration);
        ga.Run(10);
        ga.Run(10, _ => false);
        Assert.Equal(generation, ga.Generation);

        var unlimited = GeneticAlgorithm.Create<Sphere>(o => o with { Seed = 1, Parallel = false });
        unlimited.Run(7);
        Assert.Equal(7, unlimited.Generation);
    }
}
