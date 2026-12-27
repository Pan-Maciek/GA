namespace GA.Benchmarks;

[Genome] public readonly ref partial struct Tour20 { [Permutation, Gene(Length = 20)] public partial Span<int> Order { get; } }
[Genome] public readonly ref partial struct Tour50 { [Permutation, Gene(Length = 50)] public partial Span<int> Order { get; } }
[Genome] public readonly ref partial struct Tour100 { [Permutation, Gene(Length = 100)] public partial Span<int> Order { get; } }
[Genome] public readonly ref partial struct Tour200 { [Permutation, Gene(Length = 200)] public partial Span<int> Order { get; } }
[Genome] public readonly ref partial struct TourErx { [Permutation, Gene(Length = 100), EdgeRecombinationCrossover] public partial Span<int> Order { get; } }
[Genome] public readonly ref partial struct TourPos { [Permutation, Gene(Length = 100), PositionBasedCrossover] public partial Span<int> Order { get; } }
[Genome] public readonly ref partial struct TourAp { [Permutation, Gene(Length = 100), AlternatingPositionCrossover] public partial Span<int> Order { get; } }
[Genome] public readonly ref partial struct TourDisplacement { [Permutation, Gene(Length = 100), DisplacementMutation] public partial Span<int> Order { get; } }
[Genome] public readonly ref partial struct TourOrOpt { [Permutation, Gene(Length = 100), OrOptMutation] public partial Span<int> Order { get; } }
[Genome] public readonly ref partial struct TourOrOptErx { [Permutation, Gene(Length = 100), OrOptMutation, EdgeRecombinationCrossover] public partial Span<int> Order { get; } }
[Genome] public readonly ref partial struct TourMix { [Permutation, Gene(Length = 100), InversionMutation, OrOptMutation] public partial Span<int> Order { get; } }
[Genome] public readonly ref partial struct TourMixErx { [Permutation, Gene(Length = 100), InversionMutation, OrOptMutation, EdgeRecombinationCrossover] public partial Span<int> Order { get; } }
[Genome] public readonly ref partial struct TourDisplacementErx { [Permutation, Gene(Length = 100), DisplacementMutation, EdgeRecombinationCrossover] public partial Span<int> Order { get; } }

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
    [Fitness(Goal.Minimize)] public double LengthTourErx(TourErx tour) => Length(tour.Order);
    [Fitness(Goal.Minimize)] public double LengthTourPos(TourPos tour) => Length(tour.Order);
    [Fitness(Goal.Minimize)] public double LengthTourAp(TourAp tour) => Length(tour.Order);
    [Fitness(Goal.Minimize)] public double LengthTourDisplacement(TourDisplacement tour) => Length(tour.Order);
    [Fitness(Goal.Minimize)] public double LengthTourOrOpt(TourOrOpt tour) => Length(tour.Order);
    [Fitness(Goal.Minimize)] public double LengthTourOrOptErx(TourOrOptErx tour) => Length(tour.Order);
    [Fitness(Goal.Minimize)] public double LengthTourMix(TourMix tour) => Length(tour.Order);
    [Fitness(Goal.Minimize)] public double LengthTourMixErx(TourMixErx tour) => Length(tour.Order);
    [Fitness(Goal.Minimize)] public double LengthTourDisplacementErx(TourDisplacementErx tour) => Length(tour.Order);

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

/// <summary>Quadratic assignment: facility i goes to location <c>Order[i]</c>. A permutation problem without tours or neighbours.</summary>
[Genome] public readonly ref partial struct Assignment60 { [Permutation, Gene(Length = 60)] public partial Span<int> Order { get; } }
[Genome] public readonly ref partial struct AssignmentInversionCx { [Permutation, Gene(Length = 60), CycleCrossover] public partial Span<int> Order { get; } }
[Genome] public readonly ref partial struct AssignmentSwapOx { [Permutation, Gene(Length = 60), SwapMutation] public partial Span<int> Order { get; } }
[Genome] public readonly ref partial struct AssignmentSwapPmx { [Permutation, Gene(Length = 60), SwapMutation, PartiallyMappedCrossover] public partial Span<int> Order { get; } }
[Genome] public readonly ref partial struct AssignmentSwapCx { [Permutation, Gene(Length = 60), SwapMutation, CycleCrossover] public partial Span<int> Order { get; } }
[Genome] public readonly ref partial struct AssignmentSwapPos { [Permutation, Gene(Length = 60), SwapMutation, PositionBasedCrossover] public partial Span<int> Order { get; } }
[Genome] public readonly ref partial struct AssignmentSwapAp { [Permutation, Gene(Length = 60), SwapMutation, AlternatingPositionCrossover] public partial Span<int> Order { get; } }

/// <summary>Random symmetric flows and locations in the unit square. <see cref="Reference"/> is near-optimal, not proven.</summary>
[Problem]
public sealed partial class RandomAssignment
{
    private const int N = 60;
    private readonly double[] _flow = new double[N * N], _distance = new double[N * N];

    public RandomAssignment(int seed)
    {
        var random = new Random(seed);
        var x = Enumerable.Range(0, N).Select(_ => random.NextDouble()).ToArray();
        var y = Enumerable.Range(0, N).Select(_ => random.NextDouble()).ToArray();
        for (int i = 0; i < N; i++)
        {
            for (int j = 0; j < i; j++)
            {
                _flow[i * N + j] = _flow[j * N + i] = random.Next(4) == 0 ? random.Next(1, 10) : 0;
                _distance[i * N + j] = _distance[j * N + i] = Math.Sqrt(Math.Pow(x[i] - x[j], 2) + Math.Pow(y[i] - y[j], 2));
            }
        }
        Reference = IteratedLocalSearch(random, rounds: 2000);
    }

    public double Reference { get; }

    [Fitness(Goal.Minimize)] public double Cost(Assignment60 assignment) => Cost(assignment.Order);
    [Fitness(Goal.Minimize)] public double CostInversionCx(AssignmentInversionCx assignment) => Cost(assignment.Order);
    [Fitness(Goal.Minimize)] public double CostSwapOx(AssignmentSwapOx assignment) => Cost(assignment.Order);
    [Fitness(Goal.Minimize)] public double CostSwapPmx(AssignmentSwapPmx assignment) => Cost(assignment.Order);
    [Fitness(Goal.Minimize)] public double CostSwapCx(AssignmentSwapCx assignment) => Cost(assignment.Order);
    [Fitness(Goal.Minimize)] public double CostSwapPos(AssignmentSwapPos assignment) => Cost(assignment.Order);
    [Fitness(Goal.Minimize)] public double CostSwapAp(AssignmentSwapAp assignment) => Cost(assignment.Order);

    private double Cost(ReadOnlySpan<int> order)
    {
        double cost = 0;
        for (int i = 0; i < N; i++)
            for (int j = 0; j < i; j++)
                cost += _flow[i * N + j] * _distance[order[i] * N + order[j]];
        return cost;
    }

    /// <summary>Best swap improvements from a random start, then repeatedly: a few random swaps, improve again, keep if not worse.</summary>
    private double IteratedLocalSearch(Random random, int rounds)
    {
        var order = Enumerable.Range(0, N).ToArray();
        random.Shuffle(order);
        Improve(order);
        double best = Cost(order);
        for (int r = 0; r < rounds; r++)
        {
            var candidate = (int[])order.Clone();
            for (int k = random.Next(3, 12); k > 0; k--)
            {
                int i = random.Next(N), j = random.Next(N);
                (candidate[i], candidate[j]) = (candidate[j], candidate[i]);
            }
            Improve(candidate);
            double cost = Cost(candidate);
            if (cost > best) continue;
            (best, order) = (cost, candidate);
        }
        return best;
    }

    private void Improve(int[] order)
    {
        for (bool improved = true; improved;)
        {
            improved = false;
            for (int a = 0; a < N; a++)
            {
                for (int b = 0; b < a; b++)
                {
                    double delta = 0;
                    for (int k = 0; k < N; k++)
                        if (k != a && k != b)
                            delta += (_flow[a * N + k] - _flow[b * N + k]) * (_distance[order[b] * N + order[k]] - _distance[order[a] * N + order[k]]);
                    if (delta >= -1e-9) continue;
                    (order[a], order[b]) = (order[b], order[a]);
                    improved = true;
                }
            }
        }
    }
}

[Genome] public readonly ref partial struct Pack100 { [Gene(Length = 100)] public partial BitSet Taken { get; } }
[Genome] public readonly ref partial struct Pack500 { [Gene(Length = 500)] public partial BitSet Taken { get; } }

/// <summary>0/1 knapsack with a capacity constraint; <see cref="Optimum"/> is exact (dynamic programming).</summary>
[Problem]
public sealed partial class Knapsack
{
    private readonly int[] _weight, _value;
    private readonly int _capacity;

    public Knapsack(int items, int seed)
    {
        var random = new Random(seed);
        (_weight, _value) = (new int[items], new int[items]);
        for (int i = 0; i < items; i++)
        {
            _weight[i] = random.Next(10, 101);
            _value[i] = _weight[i] + random.Next(-10, 11); // value and weight correlate: greedy choices are not enough
        }
        _capacity = _weight.Sum() / 3;
        var best = new int[_capacity + 1];
        for (int i = 0; i < items; i++)
            for (int c = _capacity; c >= _weight[i]; c--)
                best[c] = Math.Max(best[c], best[c - _weight[i]] + _value[i]);
        Optimum = best[_capacity];
    }

    public double Optimum { get; }

    [Fitness(Goal.Maximize)] public double Value100(Pack100 pack) => Sum(pack.Taken, _value);
    [Fitness(Goal.Maximize)] public double Value500(Pack500 pack) => Sum(pack.Taken, _value);
    [Constraint] public double Overweight100(Pack100 pack) => Sum(pack.Taken, _weight) - _capacity;
    [Constraint] public double Overweight500(Pack500 pack) => Sum(pack.Taken, _weight) - _capacity;

    private static int Sum(BitSet taken, int[] amounts)
    {
        int sum = 0;
        foreach (int i in taken.SetBits) sum += amounts[i];
        return sum;
    }
}

[Genome] public readonly ref partial struct Real10 { [Gene(Length = 10), Domain(-5, 5)] public partial Span<double> X { get; } }
[Genome] public readonly ref partial struct Real20 { [Gene(Length = 20), Domain(-5, 5)] public partial Span<double> X { get; } }
[Genome] public readonly ref partial struct Real50 { [Gene(Length = 50), Domain(-5, 5)] public partial Span<double> X { get; } }
[Genome] public readonly ref partial struct Real50Polynomial { [Gene(Length = 50), Domain(-5, 5), PolynomialMutation] public partial Span<double> X { get; } }
[Genome] public readonly ref partial struct Real50Sbx { [Gene(Length = 50), Domain(-5, 5), SbxCrossover] public partial Span<double> X { get; } }
[Genome] public readonly ref partial struct Real50SbxPolynomial { [Gene(Length = 50), Domain(-5, 5), PolynomialMutation, SbxCrossover] public partial Span<double> X { get; } }

// Short float genes: 4 to 7 of them take their own vector path in BLX-alpha.
[Genome] public readonly ref partial struct Float4 { [Gene(Length = 4), Domain(-5, 5)] public partial Span<float> X { get; } }
[Genome] public readonly ref partial struct Float5 { [Gene(Length = 5), Domain(-5, 5)] public partial Span<float> X { get; } }
[Genome] public readonly ref partial struct Float6 { [Gene(Length = 6), Domain(-5, 5)] public partial Span<float> X { get; } }
[Genome] public readonly ref partial struct Float7 { [Gene(Length = 7), Domain(-5, 5)] public partial Span<float> X { get; } }

public enum Landscape { Rastrigin, Rosenbrock, Ackley, Griewank, Sphere, Ellipsoid, Levy, Schwefel222 }

/// <summary>
/// Standard test functions with minimum 0. The minimum is moved to a random point (different per seed), because
/// crossovers that average or blend favour the middle of the domain.
/// </summary>
[Problem]
public sealed partial class RealFunction
{
    private readonly Landscape _landscape;
    private readonly double[] _shift;

    public RealFunction(Landscape landscape, int dimensions, int seed)
    {
        _landscape = landscape;
        var random = new Random(seed);
        _shift = Enumerable.Range(0, dimensions).Select(_ => 6 * random.NextDouble() - 3).ToArray();
    }

    [Fitness(Goal.Minimize)] public double Value10(Real10 genome) => Value(genome.X);
    [Fitness(Goal.Minimize)] public double Value20(Real20 genome) => Value(genome.X);
    [Fitness(Goal.Minimize)] public double Value50(Real50 genome) => Value(genome.X);
    [Fitness(Goal.Minimize)] public double Value50Polynomial(Real50Polynomial genome) => Value(genome.X);
    [Fitness(Goal.Minimize)] public double Value50Sbx(Real50Sbx genome) => Value(genome.X);
    [Fitness(Goal.Minimize)] public double Value50SbxPolynomial(Real50SbxPolynomial genome) => Value(genome.X);

    [Fitness(Goal.Minimize)] public double ValueFloat4(Float4 genome) => Value(genome.X);
    [Fitness(Goal.Minimize)] public double ValueFloat5(Float5 genome) => Value(genome.X);
    [Fitness(Goal.Minimize)] public double ValueFloat6(Float6 genome) => Value(genome.X);
    [Fitness(Goal.Minimize)] public double ValueFloat7(Float7 genome) => Value(genome.X);

    private double Value(ReadOnlySpan<float> x)
    {
        Span<double> wide = stackalloc double[x.Length];
        for (int i = 0; i < x.Length; i++) wide[i] = x[i];
        return Value(wide);
    }

    private double Value(ReadOnlySpan<double> x)
    {
        double sum = 0, product = 1, cosines = 0;
        int n = x.Length;
        switch (_landscape)
        {
            case Landscape.Rastrigin:
                for (int i = 0; i < n; i++)
                {
                    double z = x[i] - _shift[i];
                    sum += z * z - 10 * Math.Cos(2 * Math.PI * z) + 10;
                }
                return sum;
            case Landscape.Rosenbrock: // a curved valley; neighbouring variables depend on each other
                for (int i = 0; i + 1 < n; i++)
                {
                    double z = x[i] - _shift[i] + 1, next = x[i + 1] - _shift[i + 1] + 1;
                    sum += 100 * Math.Pow(next - z * z, 2) + Math.Pow(1 - z, 2);
                }
                return sum;
            case Landscape.Ackley:
                for (int i = 0; i < n; i++)
                {
                    double z = 6 * (x[i] - _shift[i]); // usual domain about [-30, 30]
                    sum += z * z;
                    cosines += Math.Cos(2 * Math.PI * z);
                }
                return -20 * Math.Exp(-0.2 * Math.Sqrt(sum / n)) - Math.Exp(cosines / n) + 20 + Math.E;
            case Landscape.Sphere: // unimodal and separable: the easiest case
                for (int i = 0; i < n; i++)
                {
                    double z = x[i] - _shift[i];
                    sum += z * z;
                }
                return sum;
            case Landscape.Ellipsoid: // unimodal but ill-conditioned: weights from 1 to 10^6
                for (int i = 0; i < n; i++)
                {
                    double z = x[i] - _shift[i];
                    sum += Math.Pow(1e6, n > 1 ? i / (n - 1.0) : 0) * z * z;
                }
                return sum;
            case Landscape.Levy: // multimodal, minimum at z = 1 for every variable
            {
                static double W(double z) => 1 + (z - 1) / 4;
                // z = 2 (x - shift) + 1: usual domain about [-10, 10]
                double w0 = W(2 * (x[0] - _shift[0]) + 1), wn = W(2 * (x[n - 1] - _shift[n - 1]) + 1);
                sum = Math.Pow(Math.Sin(Math.PI * w0), 2) + Math.Pow(wn - 1, 2) * (1 + Math.Pow(Math.Sin(2 * Math.PI * wn), 2));
                for (int i = 0; i + 1 < n; i++)
                {
                    double w = W(2 * (x[i] - _shift[i]) + 1);
                    sum += Math.Pow(w - 1, 2) * (1 + 10 * Math.Pow(Math.Sin(Math.PI * w + 1), 2));
                }
                return sum;
            }
            case Landscape.Schwefel222: // sum plus product of |z|: unimodal, not smooth at the optimum
                for (int i = 0; i < n; i++)
                {
                    double z = Math.Abs(x[i] - _shift[i]);
                    sum += z;
                    product *= z;
                }
                return sum + product;
            default:
                for (int i = 0; i < n; i++)
                {
                    double z = 120 * (x[i] - _shift[i]); // usual domain about [-600, 600]
                    sum += z * z / 4000;
                    product *= Math.Cos(z / Math.Sqrt(i + 1));
                }
                return sum - product + 1;
        }
    }
}
