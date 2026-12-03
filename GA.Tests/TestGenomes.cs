namespace GA.Tests;

public record struct Vec3(double X, double Y, double Z);

/// <summary>Uses every storage type and every property shape.</summary>
[Genome]
public readonly ref partial struct MixedGenome
{
    [Gene(Length = 5), Domain(-2, 2)]
    public partial Span<float> Weights { get; }

    [Gene(Length = 2), Domain(-1, 1), SbxCrossover(10)]
    public partial Span<Vec3> Positions { get; }

    [Gene, Domain(-3, 3), GaussianMutation(0.2)]
    public partial ref double Bias { get; }

    [Gene, Domain(0, 50), CreepMutation(3), ArithmeticCrossover]
    public partial ref int Count { get; }

    [Gene, Domain(-10, 10)]
    public partial int Level { get; set; }

    [Binary(Bits = 12), Gene, Domain(0, 1)]
    public partial float Ratio { get; set; }

    [Binary, Gene, Domain(-7, 200), TwoPointCrossover]
    public partial int Code { get; set; }

    [Binary(Bits = 40, Gray = false), Gene, Domain(-1, 1)]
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
    [Gene(Length = 8), Domain(-5, 5)]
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
    [Gene(Length = 4), Domain(0, 1), Mutation<ToMax>, Crossover<TakeB>]
    public partial Span<float> X { get; }

    [Fitness]
    public float Value() => X[0];
}

/// <summary>Custom operators implemented explicitly: only callable through a constrained type parameter.</summary>
public struct ExplicitToMin : IMutation<float>
{
    static void IMutation<float>.Mutate(Span<float> genes, float min, float max, float rate, ref Rng rng) => genes.Fill(min);
}

public sealed class ExplicitTakeA : ICrossover<float>
{
    static void ICrossover<float>.Crossover(ReadOnlySpan<float> a, ReadOnlySpan<float> b, Span<float> child, float min, float max, ref Rng rng)
        => a.CopyTo(child);
}

/// <summary>
/// Not a readonly struct: exercises the accessor forms the generated implementation must mirror
/// (init, private set, readonly get), explicitly implemented custom operators, and a problem taking
/// the genome by 'ref readonly'.
/// </summary>
[Genome]
public ref partial struct AccessorForms
{
    [Gene, Domain(-1, 1)]
    public partial float Init { get; init; }

    [Gene, Domain(0, 10)]
    public partial int Private { get; private set; }

    [Gene, Domain(-1, 1)]
    public partial double ReadOnlyGet { readonly get; set; }

    [Binary(Bits = 8), Gene, Domain(0, 1)]
    public partial float Bin { readonly get; private set; }

    [Gene(Length = 3), Domain(0, 1), Mutation<ExplicitToMin>, Crossover<ExplicitTakeA>]
    public readonly partial Span<float> Ops { get; }

    public void SetPrivate(int value) => Private = value;

    public void SetBin(float value) => Bin = value;
}

[Problem]
public sealed partial class RefReadOnlyProblem
{
    [Fitness]
    public float Score(ref readonly AccessorForms genome) => genome.Ops[0] + genome.Private;
}

public enum Direction { North, East, South, West }

/// <summary>Non-contiguous values, an alias and a keyword member: genes must only ever hold declared values.</summary>
public enum Sparse : long { A = -5, B = 3, Alias = 3, @class = 1_000_000_000_000 }

public enum Single { Only }

/// <summary>Enum genes; the fitness rewards West and @class, so the GA has something to find.</summary>
[Genome]
public readonly ref partial struct EnumGenome
{
    [Gene] public partial Direction Heading { get; set; }

    [Gene] public partial Sparse Kind { get; set; }

    [Gene] public partial Single One { get; set; }

    [Gene, Domain(0, 3)] public partial ref int Other { get; }

    [Fitness]
    public float Score() => (Heading == Direction.West ? 1 : 0) + (Kind == Sparse.@class ? 1 : 0) + Other;
}

[Genome]
public readonly ref partial struct Counts
{
    [Gene(Length = 4), Domain(0, 10)]
    public partial Span<int> X { get; }

    public int Sum()
    {
        int s = 0;
        foreach (var x in X) s += x;
        return s;
    }
}

/// <summary>Maximize the sum subject to sum &lt;= 10 and x[0] &gt;= 3: the unconstrained optimum (40) is infeasible.</summary>
[Problem]
public sealed partial class CappedSum
{
    [Fitness]
    public float Value(Counts g) => g.Sum();

    [Constraint]
    public float Capacity(Counts g) => g.Sum() - 10;

    [Constraint]
    public double First(in Counts g) => 3 - g.X[0];
}

/// <summary>Never satisfiable: the engine must still rank by how close genomes get.</summary>
[Problem]
public sealed partial class Impossible
{
    [Fitness(Goal.Minimize)]
    public float Value(Counts g) => 0;

    [Constraint]
    public float AtLeast50(Counts g) => 50 - g.Sum();

    [Constraint]
    public float Nan(Counts g) => g.X[1] == 7 ? float.NaN : -1;
}

/// <summary>Repairs every genome so that its sum is at most 10, removing units at random.</summary>
[Problem]
public sealed partial class RepairedSum
{
    public int Repairs;

    [Fitness]
    public float Value(Counts g) => g.Sum();

    [Repair]
    public void Fit(Counts g, ref Rng rng)
    {
        Interlocked.Increment(ref Repairs);
        while (g.Sum() > 10)
        {
            int i = rng.NextInt(4);
            if (g.X[i] > 0) g.X[i]--;
        }
    }
}

/// <summary>Repair without an Rng parameter.</summary>
[Problem]
public sealed partial class EvenRepair
{
    [Fitness]
    public float Value(Counts g) => g.Sum();

    [Repair]
    public void MakeEven(Counts g)
    {
        foreach (ref var x in g.X) x &= ~1;
    }
}
