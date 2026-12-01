using GA;

namespace GA.Benchmarks;

public enum Direction { North, East, South, West }

/// <summary>
/// Touches every lane (double, bits, float, int) with a trivial fitness, so engine and operator cost dominates.
/// Layout: 4 double, 16 + 2 enum bits (1 word), 6 float, 3 int = 88-byte record.
/// </summary>
[Genome]
public readonly ref partial struct Mixed
{
    [Gene(Length = 6), Domain(-2, 2)]
    public partial Span<float> W { get; }

    [Gene(Length = 4), Domain(-3, 3)]
    public partial Span<double> D { get; }

    [Gene(Length = 3), Domain(0, 50)]
    public partial Span<int> N { get; }

    [BinaryGene(Bits = 16), Domain(-5, 5)]
    public partial float B { get; set; }

    [Gene]
    public partial Direction Heading { get; set; }

    [Fitness(Goal.Maximize)]
    public double F() => W[0] + D[1] + N[2] + B + (int)Heading;
}

/// <summary>A wide single-lane real genome (64 doubles = 512 bytes = 8 cache lines per individual).</summary>
[Genome]
public readonly ref partial struct Wide
{
    [Gene(Length = 64), Domain(-5.12, 5.12)]
    public partial Span<double> X { get; }

    [Fitness(Goal.Minimize)]
    public double SumOfSquares()
    {
        double sum = 0;
        foreach (double x in X) sum += x * x;
        return sum;
    }
}
