namespace GA.Tests;

[Collection("AllocationRegression")]
public class InjectAllocationTests
{
    [Fact]
    public void Inject_and_replace_do_not_allocate()
    {
        var ga = new GeneticAlgorithm<Counts>(new CappedSum(), o => o with { Seed = 1, PopulationSize = 100, Parallel = false });
        ga.Run(5);
        ga.Inject(ga.Best, 64);
        ga.Replace(3, ga.Best);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++)
        {
            ga.Inject(ga.Best, 64);
            ga.Replace(i, ga.Best);
        }
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }
}

public class InjectTests
{
    private static GeneticAlgorithm<Counts> Create(IProblem<Counts> problem, ulong seed = 1) =>
        new(problem, o => o with { Seed = seed, PopulationSize = 50, Parallel = false });

    private static Solution<Counts> Make(params int[] values)
    {
        var solution = Create(new CappedSum()).SnapshotBest();
        values.CopyTo(solution.Genome.X);
        return solution;
    }

    private static bool Better(GeneticAlgorithm<Counts> ga, int a, int b) => ga.Violations[a] != ga.Violations[b]
        ? ga.Violations[a] < ga.Violations[b] : ga.Scores[a] > ga.Scores[b];

    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(50)]
    public void Inject_replaces_the_worst_and_updates_scores_and_best(int count)
    {
        var ga = Create(new CappedSum());
        ga.Run(1);
        var before = Enumerable.Range(0, 50).Select(i => ga[i].X.ToArray()).ToArray();
        var ranked = Enumerable.Range(0, 50).OrderBy(i => ga.Violations[i]).ThenByDescending(i => ga.Scores[i]).ThenBy(i => i).ToArray();
        ga.Inject(Make(10, 0, 0, 0).Genome, count); // sum 10: the optimum
        foreach (int i in ranked[^count..])
        {
            Assert.Equal([10, 0, 0, 0], ga[i].X.ToArray());
            Assert.Equal(10, ga.GetFitness(i));
            Assert.Equal(0, ga.GetViolation(i));
        }
        foreach (int i in ranked[..^count]) Assert.Equal(before[i], ga[i].X.ToArray());
        Assert.Equal(10, ga.BestFitness);
        Assert.True(ga.BestIsFeasible);
        Assert.Equal(0, ga.StagnantGenerations);
        Assert.DoesNotContain(Enumerable.Range(0, 50), i => Better(ga, i, ga.BestIndex));
    }

    [Fact]
    public void Replace_by_a_worse_genome_updates_the_index_but_keeps_the_best_ever()
    {
        var ga = Create(new CappedSum());
        ga.Run(20);
        double best = ga.BestFitness;
        int index = ga.BestIndex;
        ga.Replace(index, Make(0, 9, 9, 9).Genome);
        Assert.Equal(27, ga.GetFitness(index));
        Assert.Equal((27 - 10) + 3, ga.GetViolation(index));
        Assert.NotEqual(index, ga.BestIndex);
        Assert.Equal(best, ga.BestFitness);
        Assert.True(ga.BestIsFeasible);
    }

    [Fact]
    public void Injected_genomes_are_repaired_and_the_source_is_only_read()
    {
        var ga = Create(new RepairedSum());
        var source = Make(10, 10, 10, 10);
        ga.Inject(source.Genome, 3);
        Assert.Equal([10, 10, 10, 10], source.Genome.X.ToArray());
        for (int i = 0; i < 50; i++)
        {
            Assert.True(ga[i].Sum() <= 10);
            Assert.Equal(ga[i].Sum(), ga.GetFitness(i));
        }
    }

    [Fact]
    public void A_view_of_the_own_population_can_be_injected()
    {
        var ga = Create(new CappedSum());
        int worst = Enumerable.Range(0, 50).OrderByDescending(i => ga.Violations[i]).ThenBy(i => ga.Scores[i]).ThenByDescending(i => i).First();
        var genes = ga[worst].X.ToArray();
        ga.Inject(ga[worst], 5);
        Assert.True(Enumerable.Range(0, 50).Count(i => ga[i].X.SequenceEqual(genes)) >= 5);
    }

    [Fact]
    public void Runs_with_injection_are_reproducible()
    {
        static string Run(bool parallel)
        {
            var ga = new GeneticAlgorithm<Counts>(new RepairedSum(), o => o with { Seed = 3, PopulationSize = 200, Parallel = parallel, SkipUnchangedChildren = true });
            var other = new GeneticAlgorithm<Counts>(new RepairedSum(), o => o with { Seed = 4, PopulationSize = 200, Parallel = parallel });
            for (int i = 0; i < 10; i++)
            {
                ga.Run(3);
                other.Run(3);
                ga.Inject(other[199], 4);
            }
            for (int i = 0; i < 200; i++) Assert.Equal(ga[i].Sum(), ga.GetFitness(i));
            return string.Join("|", Enumerable.Range(0, 200).Select(i => ga[i].ToString()));
        }
        Assert.Equal(Run(false), Run(true));
    }

    [Fact]
    public void Arguments_are_checked()
    {
        var ga = Create(new CappedSum());
        Assert.Throws<ArgumentOutOfRangeException>(() => ga.Inject(ga.Best, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => ga.Inject(ga.Best, 51));
        Assert.Throws<ArgumentOutOfRangeException>(() => ga.Replace(-1, ga.Best));
        Assert.Throws<ArgumentOutOfRangeException>(() => ga.Replace(50, ga.Best));
    }
}
