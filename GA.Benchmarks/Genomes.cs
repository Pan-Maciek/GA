using GA;

namespace GA.Benchmarks;

public enum Direction { North, East, South, West }

/// <summary>
/// Touches every storage type (double, bits, float, int) with a trivial fitness, so engine and operator cost dominates.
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

    [Binary(Bits = 16), Gene, Domain(-5, 5)]
    public partial float B { get; set; }

    [Gene]
    public partial Direction Heading { get; set; }

    [Fitness(Goal.Maximize)]
    public double F() => W[0] + D[1] + N[2] + B + (int)Heading;
}

/// <summary>A wide real genome (64 doubles = 512 bytes = 8 cache lines per individual).</summary>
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

/// <summary>SBX crossover on 64 doubles; the mutation is the default Gaussian.</summary>
[Genome]
public readonly ref partial struct SbxWide
{
    [Gene(Length = 64), Domain(-5.12, 5.12), SbxCrossover(15)]
    public partial Span<double> X { get; }

    [Fitness(Goal.Minimize)]
    public double SumOfSquares()
    {
        double sum = 0;
        foreach (double x in X) sum += x * x;
        return sum;
    }
}

/// <summary>
/// Every built-in mutation, on spans above and below the length (8) where they switch from geometric skips to one
/// trial per gene. Uniform crossover is cheap, so mutation dominates.
/// </summary>
[Genome]
public readonly ref partial struct Mutations
{
    [Gene(Length = 32), Domain(-1, 1), GaussianMutation(0.1), UniformCrossover]
    public partial Span<double> Gaussian { get; }

    [Gene(Length = 6), Domain(-1, 1), GaussianMutation(0.1), UniformCrossover]
    public partial Span<double> GaussianShort { get; }

    [Gene(Length = 32), Domain(-1, 1), RandomResetMutation, UniformCrossover]
    public partial Span<float> Reset { get; }

    [Gene(Length = 6), Domain(-1, 1), RandomResetMutation, UniformCrossover]
    public partial Span<float> ResetShort { get; }

    [Gene(Length = 32), Domain(0, 1000), CreepMutation(5), UniformCrossover]
    public partial Span<int> Creep { get; }

    [Gene(Length = 6), Domain(0, 1000), CreepMutation(5), UniformCrossover]
    public partial Span<int> CreepShort { get; }

    [Gene(Length = 32), Domain(0, 1000), RandomResetMutation, UniformCrossover]
    public partial Span<int> IntReset { get; }

    [Gene(Length = 6), Domain(0, 1000), RandomResetMutation, UniformCrossover]
    public partial Span<int> IntResetShort { get; }

    [Binary(Bits = 32), Gene, Domain(-1, 1)]
    public partial float Bits { get; set; }

    [Fitness(Goal.Maximize)]
    public double F() => Gaussian[0] + GaussianShort[1] + Reset[2] + ResetShort[3] + Creep[4] + CreepShort[5] + IntReset[6] + IntResetShort[0] + Bits;
}

/// <summary>64 ints bred by arithmetic crossover and creep mutation.</summary>
[Genome]
public readonly ref partial struct IntArith
{
    [Gene(Length = 64), Domain(-1000, 1000), ArithmeticCrossover, CreepMutation(5)]
    public partial Span<int> X { get; }

    [Fitness(Goal.Maximize)]
    public double F() => X[0];
}

public record struct BenchLayer([Domain(1, 64)] int Units, [Domain(0, 0.5)] float Dropout, [Domain(-1, 1)] double Weight, bool Bias);

/// <summary>64 mixed-type struct items.</summary>
[Genome]
public readonly ref partial struct LongList
{
    [Gene(Length = 64)]
    public partial Span<BenchLayer> Layers { get; }

    [Fitness(Goal.Maximize)]
    public double F() => Layers[0].Units;
}
