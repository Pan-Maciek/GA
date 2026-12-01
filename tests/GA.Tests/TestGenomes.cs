namespace GA.Tests;

public record struct Vec3(double X, double Y, double Z);

/// <summary>Uses every lane and every property shape.</summary>
[Genome]
public readonly ref partial struct MixedGenome
{
    [Gene(-2, 2, Length = 5)]
    public partial Span<float> Weights { get; }

    [Gene(-1, 1, Length = 2), SbxCrossover(10)]
    public partial Span<Vec3> Positions { get; }

    [Gene(-3, 3), GaussianMutation(0.2)]
    public partial ref double Bias { get; }

    [Gene(0, 50), CreepMutation(3), ArithmeticCrossover]
    public partial ref int Count { get; }

    [Gene(-10, 10)]
    public partial int Level { get; set; }

    [BinaryGene(0, 1, Bits = 12)]
    public partial float Ratio { get; set; }

    [BinaryGene(-7, 200), TwoPointCrossover]
    public partial int Code { get; set; }

    [BinaryGene(-1, 1, Bits = 40, Gray = false)]
    public partial double Fine { get; set; }
}

/// <summary>Sums every gene; maximizing pushes everything to the top of its domain.</summary>
[Problem]
public sealed partial class SumProblem
{
    public int Evaluations;

    /// <summary>Applies to MixedGenome (no specific method); ignores the generated defaults.</summary>
    [Options]
    public GaOptions AllGenomes() => new() { PopulationSize = 77 };

    /// <summary>Takes precedence over <see cref="AllGenomes"/> for Sphere.</summary>
    [Options(typeof(Sphere))]
    public GaOptions ForSphere(GaOptions defaults) => defaults with { PopulationSize = 123 };

    [Fitness]
    public double Sum(MixedGenome g)
    {
        Interlocked.Increment(ref Evaluations);
        double s = g.Bias + g.Count + g.Level + g.Ratio + g.Code + g.Fine;
        foreach (var w in g.Weights) s += w;
        foreach (var p in g.Positions) s += p.X + p.Y + p.Z;
        return s;
    }

    [Fitness(Goal.Minimize)]
    public float Norm(Sphere g)
    {
        float s = 0;
        foreach (var x in g.X) s += x * x;
        return s;
    }
}

/// <summary>Self-evaluating genome (shortcut) that is also evaluated by <see cref="SumProblem"/>.</summary>
[Genome]
public readonly ref partial struct Sphere
{
    [Gene(-5, 5, Length = 8)]
    public partial Span<float> X { get; }

    [Fitness(Goal.Minimize)]
    public float Value()
    {
        float s = 0;
        foreach (var x in X) s += x * x;
        return s;
    }
}

/// <summary>Custom operators: mutation forces the maximum, crossover copies parent B.</summary>
public struct ToMax : IMutation<float>
{
    public static void Mutate(Span<float> genes, float min, float max, float rate, ref Rng rng) => genes.Fill(max);
}

public struct TakeB : ICrossover<float>
{
    public static void Crossover(ReadOnlySpan<float> a, ReadOnlySpan<float> b, Span<float> child, float min, float max, ref Rng rng)
        => b.CopyTo(child);
}

[Genome]
public readonly ref partial struct CustomOps
{
    [Gene(0, 1, Length = 4), Mutation<ToMax>, Crossover<TakeB>]
    public partial Span<float> X { get; }

    [Fitness]
    public float Value() => X[0];
}
