namespace GA.Tests;

public class RateTests
{
    private static GaOptions With(IRate? rate) => new()
    {
        PopulationSize = 40, Seed = 3, Parallel = false, MaxGenerations = 100, MutationRate = rate,
    };

    private sealed record Pulse(float Low, float High) : IRate
    {
        public float Get(in RateContext run) => run.Generation % 10 == 0 ? High : Low;
    }

    private sealed record Broken(int From) : IRate
    {
        public float Get(in RateContext run) => run.Generation >= From ? float.NaN : 0.1f;
    }

    private sealed record Probe(List<RateContext> Seen) : IRate
    {
        public float Get(in RateContext run) { Seen.Add(run); return 0.1f; }
    }

    [Fact]
    public void Decay_is_linear_and_then_constant()
    {
        static float At(IRate r, int generation) => r.Get(new RateContext(generation, 100, 0, 10));
        var rate = Rate.Decay(0.10f, 0.01f);
        Assert.Equal(0.10f, At(rate, 0));
        Assert.Equal(0.055f, At(rate, 50), 1e-6f);
        Assert.Equal(0.01f, At(rate, 100));
        Assert.Equal(0.01f, At(rate, 5000));
        Assert.Equal(0.01f, At(Rate.Decay(0.10f, 0.01f, generations: 20), 20));
        Assert.Equal(0.5f, At(Rate.Decay(0f, 1f), 50), 1e-6f); // may rise
        Assert.Equal(0.01f, rate.Get(new RateContext(0, 0, 0, 10))); // MaxGenerations = 0
    }

    [Fact]
    public void Stagnation_switches_and_switches_back()
    {
        var rate = Rate.Stagnation(0.02f, 0.10f, after: 50);
        float At(int stagnant) => rate.Get(new RateContext(200, 1000, stagnant, 10));
        Assert.Equal(0.02f, At(49));
        Assert.Equal(0.10f, At(50));
        Assert.Equal(0.02f, At(0));
    }

    [Fact]
    public void The_engine_asks_once_per_generation_with_the_current_state()
    {
        var seen = new List<RateContext>();
        var ga = GeneticAlgorithm.Create<Sphere>(With(new Probe(seen)));
        var expected = new List<RateContext> { new(0, 100, 0, Sphere.GeneCount) }; // engine creation
        for (int i = 0; i < 30; i++)
        {
            expected.Add(new(ga.Generation, 100, ga.StagnantGenerations, Sphere.GeneCount));
            ga.Step();
        }
        Assert.Equal(expected, seen);
    }

    [Fact]
    public void The_current_rate_really_drives_mutation()
    {
        // Rate 0 after generation 5 and no crossover: every child is then a copy of a parent.
        var ga = GeneticAlgorithm.Create<Sphere>(With(new Switch(5)) with { CrossoverRate = 0f });
        ga.Run(5);
        Assert.Equal(1f, ga.MutationRate);
        var before = ga.Scores.ToArray().ToHashSet();
        ga.Step();
        Assert.Equal(0f, ga.MutationRate);
        Assert.All(ga.Scores.ToArray(), s => Assert.Contains(s, before));
    }

    private sealed record Switch(int At) : IRate
    {
        public float Get(in RateContext run) => run.Generation < At ? 1f : 0f;
    }

    [Fact]
    public void Fixed_rates_compare_by_value_and_null_means_the_recommended_rate()
    {
        GaOptions options = With(Rate.Fixed(0.25f));
        Assert.Equal(new FixedRate(0.25f), options.MutationRate);
        Assert.Equal("0.25", options.MutationRate!.ToString());
        Assert.Equal(0.25f, GeneticAlgorithm.Create<Sphere>(options).MutationRate);
        // Sphere is all BLX reals, so the recommended rate is half a unit per child.
        Assert.Equal(1f / (2 * Sphere.GeneCount), GeneticAlgorithm.Create<Sphere>(With(null)).MutationRate);
    }

    [Fact]
    public void Invalid_rates_are_rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>("value", () => Rate.Fixed(1.5f));
        Assert.Throws<ArgumentOutOfRangeException>("from", () => Rate.Decay(-0.1f, 0.1f));
        Assert.Throws<ArgumentOutOfRangeException>("to", () => Rate.Decay(0.1f, float.NaN));
        Assert.Throws<ArgumentOutOfRangeException>("generations", () => Rate.Decay(0.1f, 0.1f, 0));
        Assert.Throws<ArgumentOutOfRangeException>("stuck", () => Rate.Stagnation(0.1f, 2f, 5));
        Assert.Throws<ArgumentOutOfRangeException>("after", () => Rate.Stagnation(0.1f, 0.2f, 0));
        Assert.Throws<ArgumentOutOfRangeException>("MutationRate", () => GeneticAlgorithm.Create<Sphere>(With(new Broken(0))));

        // Invalid later on: the step fails before it changes anything.
        var ga = GeneticAlgorithm.Create<Sphere>(With(new Broken(3)));
        ga.Run(3);
        Assert.Throws<ArgumentOutOfRangeException>("MutationRate", () => ga.Step());
        Assert.Equal(3, ga.Generation);
    }

    [Fact]
    public void Changing_rates_stay_deterministic_in_parallel()
    {
        foreach (IRate rate in new IRate[] { Rate.Decay(0.5f, 0.01f), Rate.Stagnation(0.02f, 0.5f, 3), new Pulse(0.02f, 0.5f) })
        {
            var serial = GeneticAlgorithm.Create<Sphere>(With(rate) with { PopulationSize = 300 });
            var parallel = GeneticAlgorithm.Create<Sphere>(With(rate) with { PopulationSize = 300, Parallel = true });
            serial.Run(40);
            parallel.Run(40);
            Assert.Equal(serial.Scores.ToArray(), parallel.Scores.ToArray());
        }
    }

    // Not in parallel with other tests: their activity disturbs the per-thread allocation counter.
    [Collection("AllocationRegression")]
    public class Allocation
    {
        [Fact]
        public void Changing_rates_do_not_allocate()
        {
            foreach (IRate rate in new IRate[] { Rate.Decay(0.5f, 0.01f, 350), Rate.Stagnation(0.02f, 0.5f, 3), new Pulse(0.02f, 0.5f) })
            {
                var ga = GeneticAlgorithm.Create<Sphere>(With(rate) with { PopulationSize = 100 });
                ga.Run(50);

                long before = GC.GetAllocatedBytesForCurrentThread();
                ga.Run(300);
                Assert.Equal(0, (GC.GetAllocatedBytesForCurrentThread() - before) / 300);
            }
        }
    }
}
