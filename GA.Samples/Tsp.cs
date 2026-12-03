namespace GA.Samples;

/// <summary>
/// A tour through <see cref="Cities"/> cities: <c>Order[k]</c> is the city visited k-th. A permutation gene always
/// holds each city exactly once, so every individual is a valid tour; there is nothing to repair or penalise.
/// </summary>
[Genome]
public readonly ref partial struct Tour
{
    public const int Cities = 30;

    // Defaults: order crossover (OX1) keeps a stretch of one parent's tour and fills in the rest in the other's order;
    // inversion mutation reverses a stretch of the tour, which is exactly a 2-opt move.
    [Permutation, Gene(Length = Cities)]
    public partial Span<int> Order { get; }
}

/// <summary>
/// The travelling salesman problem with a known optimum: the cities lie on a circle (and are handed to the GA in a
/// shuffled order, so the index tells nothing), hence the best tour walks around the circle, and its length is the
/// perimeter of the regular polygon, <c>2 n sin(π / n)</c> for radius 1.
/// </summary>
[Problem]
public sealed partial class TspProblem
{
    private readonly double[] _x, _y;

    public TspProblem(int cities, int seed)
    {
        // City k sits at angle 2πk/n; the shuffle hides the order.
        var angle = Enumerable.Range(0, cities).ToArray();
        var random = new Random(seed);
        random.Shuffle(angle);
        _x = angle.Select(k => Math.Cos(2 * Math.PI * k / cities)).ToArray();
        _y = angle.Select(k => Math.Sin(2 * Math.PI * k / cities)).ToArray();
        Optimum = 2 * cities * Math.Sin(Math.PI / cities);
    }

    /// <summary>Length of the shortest tour.</summary>
    public double Optimum { get; }

    [Fitness(Goal.Minimize)]
    public double Length(Tour tour)
    {
        var order = tour.Order;
        double total = 0;
        int previous = order[^1]; // the tour is closed
        foreach (int city in order)
        {
            total += Math.Sqrt(Math.Pow(_x[city] - _x[previous], 2) + Math.Pow(_y[city] - _y[previous], 2));
            previous = city;
        }
        return total;
    }
}
