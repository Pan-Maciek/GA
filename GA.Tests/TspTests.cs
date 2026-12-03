namespace GA.Tests;

// The same problem as GA.Samples/Tsp.cs (the samples cannot be run from the tests), with a fixed seed.
[Genome]
public readonly ref partial struct TestTour
{
    public const int Cities = 30;

    [Permutation, Gene(Length = Cities)]
    public partial Span<int> Order { get; }
}

[Problem]
public sealed partial class TestTsp
{
    private readonly double[] _x, _y;

    public TestTsp(int cities, int seed)
    {
        var angle = Enumerable.Range(0, cities).ToArray();
        new Random(seed).Shuffle(angle);
        _x = angle.Select(k => Math.Cos(2 * Math.PI * k / cities)).ToArray();
        _y = angle.Select(k => Math.Sin(2 * Math.PI * k / cities)).ToArray();
        Optimum = 2 * cities * Math.Sin(Math.PI / cities);
    }

    public double Optimum { get; }

    [Fitness(Goal.Minimize)]
    public double Length(TestTour tour)
    {
        var order = tour.Order;
        double total = 0;
        int previous = order[^1];
        foreach (int city in order)
        {
            total += Math.Sqrt(Math.Pow(_x[city] - _x[previous], 2) + Math.Pow(_y[city] - _y[previous], 2));
            previous = city;
        }
        return total;
    }
}

public class TspTests
{
    [Fact]
    public void Cities_on_a_circle_are_solved_to_the_known_optimum()
    {
        var problem = new TestTsp(TestTour.Cities, seed: 7);
        var ga = new GeneticAlgorithm<TestTour>(problem, o => o with { Seed = 6 });
        ga.Run(stop: g => g.BestFitness <= problem.Optimum * 1.0001);

        Assert.Equal(2 * 30 * Math.Sin(Math.PI / 30), problem.Optimum, 12);
        Assert.True(ga.BestFitness <= problem.Optimum * 1.0001, $"{ga.BestFitness} vs optimum {problem.Optimum} after {ga.Generation} generations");
        Assert.True(ga.BestFitness >= problem.Optimum - 1e-9); // nothing beats the optimum

        var order = ga.Best.Order.ToArray();
        Assert.Equal(Enumerable.Range(0, 30), order.Order());
    }

    [Fact]
    public void The_same_seed_gives_the_same_tour_in_parallel_and_sequentially()
    {
        var problem = new TestTsp(TestTour.Cities, seed: 7);
        var serial = new GeneticAlgorithm<TestTour>(problem, o => o with { Seed = 6, Parallel = false });
        var parallel = new GeneticAlgorithm<TestTour>(problem, o => o with { Seed = 6, Parallel = true });
        serial.Run(60);
        parallel.Run(60);
        Assert.Equal(serial.BestFitness, parallel.BestFitness);
        Assert.Equal(serial.Best.ToString(), parallel.Best.ToString());
        Assert.Equal(serial.Scores.ToArray(), parallel.Scores.ToArray());
    }
}
