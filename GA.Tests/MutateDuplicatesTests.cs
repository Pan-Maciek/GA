namespace GA.Tests;

[Genome]
public readonly ref partial struct SmallInts
{
    [Gene(Length = 12), Domain(0, 3)] public partial Span<int> N { get; }

    [Fitness(Goal.Maximize)]
    public double Sum() { double s = 0; foreach (int n in N) s += n; return s; }
}

/// <summary>Only 4 distinct genomes, so a population is bound to have duplicates.</summary>
[Genome]
public readonly ref partial struct TwoBits
{
    [Binary(Bits = 2), Gene, Domain(0, 3)] public partial int N { get; set; }

    [Fitness(Goal.Maximize)] public double Value() => N;
}

public class MutateDuplicatesTests
{
    private static int Distinct(GeneticAlgorithm<SmallInts> ga)
    {
        var seen = new HashSet<string>();
        for (int i = 0; i < ga.PopulationSize; i++) seen.Add(string.Join(",", ga[i].N.ToArray()));
        return seen.Count;
    }

    private static GeneticAlgorithm<SmallInts> Run(bool mutate, bool parallel = false, bool skip = false)
    {
        var ga = GeneticAlgorithm.Create<SmallInts>(o => o with
        {
            Seed = 4, PopulationSize = 200, EliteCount = 2, MutateDuplicates = mutate, MutationRate = Rate.Fixed(0.03f), Parallel = parallel, SkipUnchangedChildren = skip,
        });
        ga.Run(60);
        return ga;
    }

    [Fact]
    public void Duplicates_are_replaced_and_every_score_matches_its_genes()
    {
        Assert.True(Distinct(Run(false)) < 100); // mostly copies without it
        var ga = Run(true);
        Assert.True(Distinct(ga) >= 190, $"{Distinct(ga)} distinct");
        Assert.Equal(36, ga.BestFitness); // the elite is not touched
        for (int i = 0; i < 200; i++) Assert.Equal(ga[i].Sum(), ga.GetFitness(i));
    }

    [Fact]
    public void Results_do_not_depend_on_threads_or_on_skipping_unchanged_children()
    {
        var expected = Run(true);
        foreach (var ga in new[] { Run(true, parallel: true), Run(true, skip: true), Run(true, parallel: true, skip: true) })
        {
            Assert.Equal(expected.Scores.ToArray(), ga.Scores.ToArray());
            for (int i = 0; i < 200; i++) Assert.Equal(expected[i].ToString(), ga[i].ToString());
        }
    }

    [Fact]
    public void It_gives_up_when_there_are_not_enough_distinct_genomes_or_mutation_is_off()
    {
        var tiny = GeneticAlgorithm.Create<TwoBits>(o => o with { Seed = 1, PopulationSize = 50, MutateDuplicates = true });
        tiny.Run(20);
        Assert.Equal(3, tiny.BestFitness);
        var off = GeneticAlgorithm.Create<TwoBits>(o => o with { Seed = 1, PopulationSize = 50, MutateDuplicates = true, MutationRate = Rate.Fixed(0) });
        off.Run(20);
        Assert.Equal(20, off.Generation);
    }
}

[Collection("AllocationRegression")]
public class MutateDuplicatesAllocationTests
{
    [Fact]
    public void Serial_steps_do_not_allocate()
    {
        var ga = GeneticAlgorithm.Create<SmallInts>(o => o with { Seed = 1, PopulationSize = 200, Parallel = false, MutateDuplicates = true });
        ga.Run(60);
        long before = GC.GetAllocatedBytesForCurrentThread();
        ga.Run(300);
        Assert.Equal(0, (GC.GetAllocatedBytesForCurrentThread() - before) / 300);
    }
}
