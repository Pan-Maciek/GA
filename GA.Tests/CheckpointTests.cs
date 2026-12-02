namespace GA.Tests;

[Genome]
public readonly ref partial struct LayoutA { [Gene(Length = 4), Domain(-1, 1)] public partial Span<float> X { get; } }

[Genome]
public readonly ref partial struct LayoutSame { [Gene(Length = 4), Domain(-1, 1), UniformCrossover, GaussianMutation(0.3)] public partial Span<float> X { get; } }

[Genome]
public readonly ref partial struct LayoutDomain { [Gene(Length = 4), Domain(-2, 1)] public partial Span<float> X { get; } }

[Genome]
public readonly ref partial struct LayoutName { [Gene(Length = 4), Domain(-1, 1)] public partial Span<float> Y { get; } }

[Genome]
public readonly ref partial struct LayoutParentA { [Gene] public partial LayoutA Child { get; } }

[Genome]
public readonly ref partial struct LayoutParentDomain { [Gene] public partial LayoutDomain Child { get; } }

public class CheckpointTests
{
    private static readonly TestTsp Problem = new(TestTour.Cities, seed: 7);

    private static GaOptions Options(GaOptions o) => o with
    {
        Seed = 5, PopulationSize = 80, MaxGenerations = 100, EliteCount = 0, MutateDuplicates = true,
        MutationRate = Rate.Stagnation(normal: 0.1f, stuck: 0.5f, after: 3), Selection = Selection.StochasticUniversalSampling,
    };

    private static MemoryStream Save<T>(GeneticAlgorithm<T> ga) where T : IGenome<T>, allows ref struct
    {
        var stream = new MemoryStream();
        ga.SaveCheckpoint(stream);
        stream.Position = 0;
        return stream;
    }

    [Fact]
    public void A_resumed_run_is_the_run_that_was_not_interrupted()
    {
        var whole = new GeneticAlgorithm<TestTour>(Problem, Options);
        whole.Run(100);

        var first = new GeneticAlgorithm<TestTour>(Problem, Options);
        first.Run(37);
        var resumed = GeneticAlgorithm.Resume(Problem, Save(first), Options);
        Assert.Equal(first.Scores.ToArray(), resumed.Scores.ToArray());
        Assert.Equal((first.Generation, first.BestFitness, first.BestIndex, first.StagnantGenerations, first.MutationRate, first.Elapsed),
            (resumed.Generation, resumed.BestFitness, resumed.BestIndex, resumed.StagnantGenerations, resumed.MutationRate, resumed.Elapsed));
        Assert.Equal(first.Best.ToString(), resumed.Best.ToString());

        resumed.Run(63);
        Assert.Equal(whole.Scores.ToArray(), resumed.Scores.ToArray());
        Assert.Equal(whole.Best.ToString(), resumed.Best.ToString());
        Assert.Equal(whole.StagnantGenerations, resumed.StagnantGenerations);
        for (int i = 0; i < 80; i++) Assert.Equal(whole[i].ToString(), resumed[i].ToString());
    }

    [Fact]
    public void The_seed_and_constraint_violations_are_restored()
    {
        var first = GeneticAlgorithm.Create<Sphere>(o => o with { Seed = null, PopulationSize = 50 });
        first.Run(5);
        var a = GeneticAlgorithm.Resume<Sphere>(Save(first), o => o with { PopulationSize = 50 });
        first.Run(10);
        a.Run(10);
        Assert.Equal(first.Scores.ToArray(), a.Scores.ToArray());
        Assert.Equal(first.Violations.ToArray(), a.Violations.ToArray());

        var other = GeneticAlgorithm.Resume<Sphere>(Save(first), o => o with { PopulationSize = 50, Seed = 123 });
        first.Run(1);
        other.Run(1);
        Assert.NotEqual(first.Scores.ToArray(), other.Scores.ToArray());
    }

    [Fact]
    public void Metadata_can_be_read_on_its_own_and_files_are_replaced()
    {
        string directory = Directory.CreateTempSubdirectory("ga-checkpoint").FullName;
        try
        {
            string path = Path.Combine(directory, "run.ga");
            var ga = new GeneticAlgorithm<TestTour>(Problem, Options);
            ga.SaveCheckpoint(path);
            ga.Run(12);
            ga.SaveCheckpoint(path);

            var info = CheckpointInfo.Read(path);
            Assert.Equal("GA.Tests.TestTour", info.GenomeType);
            Assert.Equal((12, 80, 5UL, Goal.Minimize, ga.BestFitness, ga.Elapsed),
                (info.Generation, info.PopulationSize, info.Seed, info.Goal, info.BestFitness, info.Elapsed));
            Assert.InRange(info.SavedAt, DateTime.UtcNow.AddMinutes(-5), DateTime.UtcNow);
            Assert.Equal(12, GeneticAlgorithm.Resume(Problem, path, Options).Generation);
            Assert.Equal([path], Directory.GetFiles(directory)); // no temporary file left
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Damaged_and_foreign_checkpoints_are_rejected()
    {
        var ga = new GeneticAlgorithm<TestTour>(Problem, Options);
        byte[] good = Save(ga).ToArray();
        void Rejects(byte[] bytes) => Assert.Throws<InvalidDataException>(() => GeneticAlgorithm.Resume(Problem, new MemoryStream(bytes), Options));

        Rejects([]);
        Rejects([1, 2, 3]);
        Rejects(new byte[500]);
        foreach (int length in new[] { 12, 20, 100, good.Length / 2, good.Length - 1 }) Rejects(good[..length]);
        foreach (int at in new[] { 0, 8, 13, 60, good.Length / 2, good.Length - 1 })
        {
            byte[] bad = [.. good];
            bad[at] ^= 0x10;
            Rejects(bad);
        }
        Assert.Throws<InvalidDataException>(() => GeneticAlgorithm.Resume(Problem, new MemoryStream(good), o => Options(o) with { PopulationSize = 81 }));
        Assert.Throws<InvalidDataException>(() => GeneticAlgorithm.Resume<Sphere>(new MemoryStream(good), o => o with { PopulationSize = 80 }));
    }

    [Fact]
    public void The_layout_hash_covers_names_and_domains_but_not_operators()
    {
        Assert.NotEqual(0UL, GenomeLayout.Of<LayoutA>());
        Assert.Equal(GenomeLayout.Of<LayoutA>(), GenomeLayout.Of<LayoutSame>());
        Assert.NotEqual(GenomeLayout.Of<LayoutA>(), GenomeLayout.Of<LayoutDomain>());
        Assert.NotEqual(GenomeLayout.Of<LayoutA>(), GenomeLayout.Of<LayoutName>());
        Assert.NotEqual(GenomeLayout.Of<LayoutParentA>(), GenomeLayout.Of<LayoutParentDomain>());
    }
}
