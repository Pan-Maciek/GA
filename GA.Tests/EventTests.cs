namespace GA.Tests;

public class EventTests
{
    private static GeneticAlgorithm<Sphere> Create(bool parallel = false) => GeneticAlgorithm.Create<Sphere>(new GaOptions
    {
        PopulationSize = 30, EliteCount = 0, Seed = 5, Parallel = parallel, Selection = Selection.Tournament(1), MutationRate = Rate.Fixed(1f),
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Events_follow_the_run(bool parallel)
    {
        var ga = Create(parallel);
        int thread = Environment.CurrentManagedThreadId;
        double best = ga.BestFitness;
        int improvedIn = 0, improvements = 0;
        var generations = new List<int>();
        ga.BestImproved += g =>
        {
            Assert.Same(ga, g);
            Assert.Equal(thread, Environment.CurrentManagedThreadId);
            Assert.True(g.BestFitness < best);
            Assert.Equal(generations.Count + 1, g.Generation); // before GenerationCompleted
            (best, improvedIn) = (g.BestFitness, g.Generation);
            improvements++;
        };
        ga.GenerationCompleted += g =>
        {
            Assert.Equal(thread, Environment.CurrentManagedThreadId);
            Assert.Equal(best, g.BestFitness); // no improvement went unreported
            Assert.Equal(g.Generation - improvedIn, g.StagnantGenerations);
            generations.Add(g.Generation);
        };
        ga.Run(200);
        Assert.Equal(Enumerable.Range(1, 200), generations);
        Assert.InRange(improvements, 1, 199);
    }

    [Fact]
    public void Handlers_do_not_change_the_result_and_their_time_does_not_count()
    {
        var plain = Create();
        plain.Run(20);
        var watched = Create();
        watched.GenerationCompleted += _ => Thread.Sleep(20);
        watched.Run(20);
        Assert.Equal(plain.Scores.ToArray(), watched.Scores.ToArray());
        Assert.True(watched.Elapsed < TimeSpan.FromMilliseconds(400), $"{watched.Elapsed}");
    }

    [Fact]
    public void A_handler_can_cancel_the_run()
    {
        var ga = Create();
        using var cts = new CancellationTokenSource();
        ga.GenerationCompleted += g => { if (g.Generation == 7) cts.Cancel(); };
        Assert.Equal(StopReason.Canceled, ga.Run(100, cts.Token));
        Assert.Equal(7, ga.Generation);
    }

    [Fact]
    public void A_run_can_continue_after_a_handler_threw()
    {
        var ga = Create();
        Action<GeneticAlgorithm<Sphere>> fail = _ => throw new InvalidOperationException();
        ga.GenerationCompleted += fail;
        Assert.Throws<InvalidOperationException>(() => ga.Run(10));
        ga.GenerationCompleted -= fail;
        ga.Run(19);
        var plain = Create();
        plain.Run(20);
        Assert.Equal(plain.Scores.ToArray(), ga.Scores.ToArray());
    }
}
