using GA;

namespace GA.Samples;

// Genes sized at run time: Gene.Runtime in place of a constant Length or MaxLength. The genome gets a nested Shape class
// that takes the lengths; every other gene keeps its constant offset, so the generated code stays as fast as possible.

/// <summary>
/// A tour through any number of cities: the same genome serves every problem size. <see cref="CircleTspProblem"/>
/// gives the length through its <c>[Shape]</c> method.
/// </summary>
[Genome]
public readonly ref partial struct AnyTour
{
    [Permutation, Gene(Length = Gene.Runtime)]
    public partial Span<int> Order { get; }
}

/// <summary>
/// The circle TSP of <see cref="TspProblem"/> with the number of cities chosen when the problem is created; the
/// <c>[Shape]</c> method sizes the tour to match.
/// </summary>
[Problem]
public sealed partial class CircleTspProblem
{
    private readonly double[] _x, _y;

    public CircleTspProblem(int cities, int seed)
    {
        var angle = Enumerable.Range(0, cities).ToArray();
        new Random(seed).Shuffle(angle);
        _x = angle.Select(k => Math.Cos(2 * Math.PI * k / cities)).ToArray();
        _y = angle.Select(k => Math.Sin(2 * Math.PI * k / cities)).ToArray();
        Optimum = 2 * cities * Math.Sin(Math.PI / cities);
    }

    public int Cities => _x.Length;

    /// <summary>Length of the shortest tour.</summary>
    public double Optimum { get; }

    // Called once, when the engine is created; also gives the recommended options for this size.
    [Shape]
    public AnyTour.Shape Shape() => new(orderLength: Cities);

    [Fitness(Goal.Minimize)]
    public double Length(AnyTour tour)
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

/// <summary>
/// Rastrigin in any number of dimensions. It evaluates itself, so the shape goes straight to the engine:
/// <c>GeneticAlgorithm.Create&lt;AnyRastrigin&gt;(new AnyRastrigin.Shape(xLength: 10))</c>.
/// </summary>
[Genome]
public readonly ref partial struct AnyRastrigin
{
    [Gene(Length = Gene.Runtime), Domain(-5.12, 5.12), GaussianMutation(0.05), SbxCrossover(15)]
    public partial Span<double> X { get; }

    [Fitness(Goal.Minimize)]
    public double Value()
    {
        double sum = 10.0 * X.Length;
        foreach (double x in X)
            sum += x * x - 10.0 * Math.Cos(2.0 * Math.PI * x);
        return sum;
    }
}

/// <summary>
/// Change for an amount in as few coins as possible: a variable-length list of coins whose longest length depends on
/// the amount. Each gene is an index into <see cref="ChangeProblem.Denominations"/>.
/// </summary>
[Genome]
public readonly ref partial struct Change
{
    [Gene(MinLength = 1, MaxLength = Gene.Runtime), Domain(0, 7)]
    public partial Span<byte> Coins { get; }
}

/// <summary>
/// Pays <see cref="Amount"/> in euro cents. The euro coins are a canonical system, so the greedy answer is the optimum;
/// the GA does not know it. The longest list allowed is the amount in the largest coin, plus a margin.
/// </summary>
[Problem]
public sealed partial class ChangeProblem(int amount)
{
    public static readonly int[] Denominations = [1, 2, 5, 10, 20, 50, 100, 200];

    public int Amount => amount;

    /// <summary>Fewest coins that pay <see cref="Amount"/> exactly.</summary>
    public int Optimum
    {
        get
        {
            int left = amount, coins = 0;
            for (int i = Denominations.Length - 1; i >= 0; i--)
            {
                coins += left / Denominations[i];
                left %= Denominations[i];
            }
            return coins;
        }
    }

    [Shape]
    public Change.Shape Shape() => new(coinsMaxLength: amount / Denominations[^1] + 10);

    // Each cent off costs more than any coin, so exact payment always wins.
    [Fitness(Goal.Minimize)]
    public double Coins(Change change)
    {
        int paid = 0;
        foreach (byte coin in change.Coins)
            paid += Denominations[coin];
        return change.Coins.Length + 100 * Math.Abs(paid - amount);
    }

    public static string Describe(Change change) =>
        string.Join(" + ", change.Coins.ToArray().Select(c => Denominations[c]).OrderDescending());
}
