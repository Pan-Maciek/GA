using System.Diagnostics;

namespace GA.Tests;

public class RunControlTests
{
    private static GeneticAlgorithm<Sphere> Create(TimeSpan? maxDuration = null) =>
        GeneticAlgorithm.Create<Sphere>(o => o with { Seed = 1, PopulationSize = 30, Parallel = false, MaxGenerations = 20, MaxDuration = maxDuration });

    [Fact]
    public void Every_stop_reason_is_reported()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.Equal(StopReason.MaxGenerations, Create().Run());
        Assert.Equal(StopReason.MaxGenerations, Create().Run(5));
        Assert.Equal(StopReason.MaxGenerations, Create().Run(_ => false));
        Assert.Equal(StopReason.Condition, Create().Run(g => g.Generation == 3));
        Assert.Equal(StopReason.Condition, Create().Run(3, g => g.Generation == 3)); // reached by the very last generation
        Assert.Equal(StopReason.MaxDuration, Create(TimeSpan.FromTicks(1)).Run());
        Assert.Equal(StopReason.Canceled, Create().Run(cancelled.Token));
        Assert.Equal(StopReason.Canceled, Create().Run(5, cancelled.Token));
        Assert.Equal(StopReason.Canceled, Create().Run(_ => false, cancelled.Token));
        Assert.Equal(StopReason.Canceled, Create().Run(5, _ => false, cancelled.Token));
        Assert.Equal(StopReason.Condition, Create().Run(_ => true, cancelled.Token)); // reaching the goal wins
    }

    [Fact]
    public void A_cancelled_run_can_be_continued_with_the_same_result()
    {
        var ga = Create();
        using var cts = new CancellationTokenSource();
        Assert.Equal(StopReason.Canceled, ga.Run(20, g => { if (g.Generation == 7) cts.Cancel(); return false; }, cts.Token));
        Assert.Equal(7, ga.Generation);
        Assert.Equal(StopReason.MaxGenerations, ga.Run(13));

        var whole = Create();
        whole.Run(20);
        Assert.Equal(whole.Scores.ToArray(), ga.Scores.ToArray());
    }

    [Theory]
    [InlineData(50, 5000, 1)]      // slow: one by one
    [InlineData(1000, 5000, 1)]
    [InlineData(50, 10, 5)]        // 50 us per chunk
    [InlineData(50, 0.1, 16)]      // cheap: grouped
    [InlineData(2048, 0.1, 42)]    // cheap: four chunks per thread
    [InlineData(2048, 50, 10)]     // at most 500 us per chunk
    [InlineData(100000, 0.1, 512)]
    public void Chunk_size_follows_the_measured_cost(int count, double microseconds, int expected)
        => Assert.Equal(expected, GeneticAlgorithm<Sphere>.ChunkSize(count, 12, microseconds * Stopwatch.Frequency / 1e6));

    [Fact]
    public void The_first_generation_uses_small_chunks_but_not_too_many()
    {
        Assert.Equal(1, GeneticAlgorithm<Sphere>.ChunkSize(50, 12, 0));
        Assert.Equal(64, GeneticAlgorithm<Sphere>.ChunkSize(65536, 12, 0));
    }
}
