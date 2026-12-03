namespace GA.Benchmarks;

[Genome] public readonly ref partial struct Tour20 { [Permutation, Gene(Length = 20)] public partial Span<int> Order { get; } }
[Genome] public readonly ref partial struct Tour50 { [Permutation, Gene(Length = 50)] public partial Span<int> Order { get; } }
[Genome] public readonly ref partial struct Tour100 { [Permutation, Gene(Length = 100)] public partial Span<int> Order { get; } }
[Genome] public readonly ref partial struct Tour200 { [Permutation, Gene(Length = 200)] public partial Span<int> Order { get; } }

/// <summary>Random cities in the unit square. <see cref="Reference"/> is a near-optimal tour length, not a proven optimum.</summary>
[Problem]
public sealed partial class RandomTsp
{
    private readonly double[] _x, _y;

    public RandomTsp(int cities, int seed)
    {
        var random = new Random(seed);
        _x = new double[cities];
        _y = new double[cities];
        for (int i = 0; i < cities; i++) (_x[i], _y[i]) = (random.NextDouble(), random.NextDouble());
        Reference = IteratedLocalSearch(random, rounds: 100 * cities);
    }

    public double Reference { get; }

    [Fitness(Goal.Minimize)] public double Length20(Tour20 tour) => Length(tour.Order);
    [Fitness(Goal.Minimize)] public double Length50(Tour50 tour) => Length(tour.Order);
    [Fitness(Goal.Minimize)] public double Length100(Tour100 tour) => Length(tour.Order);
    [Fitness(Goal.Minimize)] public double Length200(Tour200 tour) => Length(tour.Order);

    private double Length(ReadOnlySpan<int> order)
    {
        double total = 0;
        int previous = order[^1]; // the tour is closed
        foreach (int city in order)
        {
            total += Distance(previous, city);
            previous = city;
        }
        return total;
    }

    private double Distance(int a, int b)
    {
        double dx = _x[a] - _x[b], dy = _y[a] - _y[b];
        return Math.Sqrt(dx * dx + dy * dy);
    }

    /// <summary>2-opt from a random tour, then repeatedly: exchange two sections (double bridge), 2-opt, keep if not longer.</summary>
    private double IteratedLocalSearch(Random random, int rounds)
    {
        int n = _x.Length;
        var tour = Enumerable.Range(0, n).ToArray();
        random.Shuffle(tour);
        TwoOpt(tour);
        double best = Length(tour);
        var candidate = new int[n];
        for (int r = 0; r < rounds; r++)
        {
            // Sections of at most 30 cities keep the change local, so most of the tour stays good.
            int a = random.Next(1, n - 2), b = random.Next(a + 1, Math.Min(n - 1, a + 30) + 1), c = random.Next(b, Math.Min(n, b + 30)) + 1;
            c = Math.Min(c, n);
            tour.AsSpan(0, a).CopyTo(candidate);
            tour.AsSpan(b, c - b).CopyTo(candidate.AsSpan(a));
            tour.AsSpan(a, b - a).CopyTo(candidate.AsSpan(a + c - b));
            tour.AsSpan(c).CopyTo(candidate.AsSpan(c));
            TwoOpt(candidate);
            double length = Length(candidate);
            if (length > best) continue;
            best = length;
            (tour, candidate) = (candidate, tour);
        }
        return best;
    }

    private void TwoOpt(int[] tour)
    {
        int n = tour.Length;
        for (bool improved = true; improved;)
        {
            improved = false;
            for (int i = 0; i < n - 1; i++)
            {
                for (int j = i + 2; j < n; j++)
                {
                    int a = tour[i], b = tour[i + 1], c = tour[j], d = tour[(j + 1) % n];
                    if (a == d || Distance(a, c) + Distance(b, d) >= Distance(a, b) + Distance(c, d) - 1e-12) continue;
                    Array.Reverse(tour, i + 1, j - i);
                    improved = true;
                }
            }
        }
    }
}

[Genome]
public readonly ref partial struct Pack
{
    [Gene(Length = 100)] public partial BitSet Taken { get; }
}

/// <summary>0/1 knapsack with a capacity constraint; <see cref="Optimum"/> is exact (dynamic programming).</summary>
[Problem]
public sealed partial class Knapsack
{
    private readonly int[] _weight = new int[100], _value = new int[100];
    private readonly int _capacity;

    public Knapsack(int seed)
    {
        var random = new Random(seed);
        for (int i = 0; i < _weight.Length; i++)
        {
            _weight[i] = random.Next(10, 101);
            _value[i] = _weight[i] + random.Next(-10, 11); // value and weight correlate: greedy choices are not enough
        }
        _capacity = _weight.Sum() / 3;
        var best = new int[_capacity + 1];
        for (int i = 0; i < _weight.Length; i++)
            for (int c = _capacity; c >= _weight[i]; c--)
                best[c] = Math.Max(best[c], best[c - _weight[i]] + _value[i]);
        Optimum = best[_capacity];
    }

    public double Optimum { get; }

    [Fitness(Goal.Maximize)] public double Value(Pack pack) => Sum(pack, _value);
    [Constraint] public double Overweight(Pack pack) => Sum(pack, _weight) - _capacity;

    private static int Sum(Pack pack, int[] amounts)
    {
        int sum = 0;
        foreach (int i in pack.Taken.SetBits) sum += amounts[i];
        return sum;
    }
}

/// <summary>Multimodal, global minimum 0; the default operators for real genes.</summary>
[Genome]
public readonly ref partial struct Rastrigin20
{
    [Gene(Length = 20), Domain(-5.12, 5.12)] public partial Span<double> X { get; }

    [Fitness(Goal.Minimize)]
    public double Value()
    {
        double sum = 10.0 * X.Length;
        foreach (double x in X) sum += x * x - 10.0 * Math.Cos(2.0 * Math.PI * x);
        return sum;
    }
}
