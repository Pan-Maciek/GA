namespace GA.Tests;

/// <summary>Plain reference problem: no [Initialize], same fitness as the seeded ones.</summary>
[Problem]
public sealed partial class PlainSum
{
    [Fitness]
    public float Value(Counts g) => g.Sum();
}

/// <summary>Seeds individuals 0..2 with known solutions by index; everything else stays random.</summary>
[Problem]
public sealed partial class SeededByIndex
{
    [Fitness]
    public float Value(Counts g) => g.Sum();

    [Initialize]
    public void Seed(Counts g, int index)
    {
        if (index >= 3) return;
        g.X.Fill(index + 1);
    }
}

/// <summary>Writes only gene 0, from the individual's own generator.</summary>
[Problem]
public sealed partial class SeededByRng
{
    [Fitness]
    public float Value(Counts g) => g.Sum();

    [Initialize]
    public void Seed(in Counts g, ref Rng rng) => g.X[0] = rng.NextInt(3);
}

[Problem]
public sealed partial class SeededByIndexAndRng
{
    [Fitness]
    public float Value(Counts g) => g.Sum();

    [Initialize]
    public void Seed(Counts g, int index, ref Rng rng)
    {
        g.X[0] = index;
        g.X[1] = rng.NextInt(3);
    }
}

/// <summary>Initialize writes out-of-domain values; repair caps them, so repair must run second.</summary>
[Problem]
public sealed partial class SeededThenRepaired
{
    [Fitness]
    public float Value(Counts g) => g.Sum();

    [Initialize]
    public void Seed(Counts g, int index) => g.X[0] = 20;

    [Repair]
    public void Cap(Counts g) => g.X[0] = Math.Min(g.X[0], 10);
}

/// <summary>No repair: out-of-domain values are not clamped.</summary>
[Problem]
public sealed partial class SeededOutOfDomain
{
    [Fitness]
    public float Value(Counts g) => g.Sum();

    [Initialize]
    public void Seed(Counts g, int index) => g.X[0] = 99;
}

/// <summary>The known optimum is seeded at index 7; fitness is flat otherwise, so only elitism can keep it.</summary>
[Problem]
public sealed partial class SeededOptimum
{
    [Fitness]
    public float Value(Counts g) => g.X[0] == 7 && g.X[1] == 7 && g.X[2] == 7 && g.X[3] == 7 ? 100 : 0;

    [Initialize]
    public void Seed(Counts g, int index)
    {
        if (index == 7) g.X.Fill(7);
    }
}

[Genome]
public readonly ref partial struct Level
{
    [Gene, Domain(0, 1)]
    public partial ref float V { get; }
}

/// <summary>Two genomes, only one of them seeded each way.</summary>
[Problem]
public sealed partial class TwoGenomes
{
    [Fitness]
    public float Value(Counts g) => g.Sum();

    [Fitness]
    public float Value(Level g) => g.V;

    [Initialize]
    public void SeedCounts(Counts g, int index) => g.X[0] = 9;

    [Initialize]
    public void SeedLevel(Level g, ref Rng rng) => g.V = 0.5f;
}

public class InitializeTests
{
    private static GeneticAlgorithm<Counts> Create<TProblem>(TProblem problem, int seed = 1, int population = 50, bool parallel = true, int generations = 0)
        where TProblem : IProblem<Counts>
        => new(problem, o => o with { Seed = (ulong)seed, PopulationSize = population, Parallel = parallel, MaxGenerations = generations });

    [Fact]
    public void Known_solutions_land_at_their_indices_and_are_scored()
    {
        var ga = Create(new SeededByIndex());
        for (int i = 0; i < 3; i++)
        {
            Assert.All(ga[i].X.ToArray(), x => Assert.Equal(i + 1, x));
            Assert.Equal(4 * (i + 1), ga.GetFitness(i));
        }
    }

    [Fact]
    public void Untouched_individuals_equal_a_run_without_initialize()
    {
        var seeded = Create(new SeededByIndex());
        var plain = Create(new PlainSum());
        for (int i = 3; i < seeded.PopulationSize; i++)
        {
            Assert.Equal(plain[i].X.ToArray(), seeded[i].X.ToArray());
            Assert.Equal(plain.GetFitness(i), seeded.GetFitness(i));
        }
        Assert.NotEqual(plain[0].X.ToArray(), seeded[0].X.ToArray());
    }

    [Fact]
    public void Genes_that_are_not_written_keep_their_random_values()
    {
        var seeded = Create(new SeededByRng());
        var plain = Create(new PlainSum());
        for (int i = 0; i < seeded.PopulationSize; i++)
        {
            Assert.InRange(seeded[i].X[0], 0, 2);
            Assert.Equal(plain[i].X.ToArray()[1..], seeded[i].X.ToArray()[1..]);
        }
    }

    [Fact]
    public void Index_and_rng_signature_gets_both()
    {
        var ga = Create(new SeededByIndexAndRng(), population: 8);
        var plain = Create(new PlainSum(), population: 8);
        for (int i = 0; i < 8; i++)
        {
            Assert.Equal(i, ga[i].X[0]);
            Assert.InRange(ga[i].X[1], 0, 2);
            Assert.Equal(plain[i].X.ToArray()[2..], ga[i].X.ToArray()[2..]);
        }
    }

    [Fact]
    public void Rng_is_per_individual_and_seed_dependent()
    {
        var a = Create(new SeededByRng(), seed: 1);
        var again = Create(new SeededByRng(), seed: 1);
        var b = Create(new SeededByRng(), seed: 2);
        int[] Genes(GeneticAlgorithm<Counts> ga) => Enumerable.Range(0, ga.PopulationSize).Select(i => ga[i].X[0]).ToArray();
        Assert.Equal(Genes(a), Genes(again));
        Assert.NotEqual(Genes(a), Genes(b));
        Assert.Contains(Genes(a), x => x != Genes(a)[0]); // not one shared generator state
    }

    [Fact]
    public void Initialize_runs_before_repair_and_is_not_clamped_by_itself()
    {
        var repaired = Create(new SeededThenRepaired());
        for (int i = 0; i < repaired.PopulationSize; i++) Assert.Equal(10, repaired[i].X[0]);

        var raw = Create(new SeededOutOfDomain());
        for (int i = 0; i < raw.PopulationSize; i++) Assert.Equal(99, raw[i].X[0]);
        Assert.Equal(raw[0].Sum(), raw.GetFitness(0));
    }

    [Fact]
    public void Parallel_equals_sequential()
    {
        static int[] Run(bool parallel)
        {
            var ga = Create(new SeededByIndexAndRng(), seed: 3, population: 300, parallel: parallel, generations: 10);
            ga.Run();
            return [.. Enumerable.Range(0, ga.PopulationSize).SelectMany(i => ga[i].X.ToArray())];
        }
        Assert.Equal(Run(false), Run(true));
    }

    [Fact]
    public void Problems_without_initialize_are_unchanged()
    {
        static bool Implements(Type problem) => problem.GetInterfaceMap(typeof(IProblem<Counts>)).TargetMethods
            .Any(m => m.Name.EndsWith("Initialize") && m.DeclaringType == problem);
        Assert.False(Implements(typeof(PlainSum))); // the interface's default no-op is used
        Assert.True(Implements(typeof(SeededByIndex)));
    }

    [Fact]
    public void A_seeded_optimum_survives_through_elitism()
    {
        var ga = Create(new SeededOptimum(), population: 20, generations: 25);
        Assert.Equal(100, ga.BestFitness);
        ga.Run();
        Assert.Equal(100, ga.BestFitness);
        Assert.Equal([7, 7, 7, 7], ga.Best.X.ToArray());
    }

    [Fact]
    public void Several_genomes_each_get_their_own_initializer()
    {
        var problem = new TwoGenomes();
        var counts = new GeneticAlgorithm<Counts>(problem, o => o with { Seed = 1, PopulationSize = 10 });
        var levels = new GeneticAlgorithm<Level>(problem, o => o with { Seed = 1, PopulationSize = 10 });
        for (int i = 0; i < 10; i++)
        {
            Assert.Equal(9, counts[i].X[0]);
            Assert.Equal(0.5f, levels[i].V);
        }
    }
}
