using static GA.Tests.GeneratorTests;

namespace GA.Tests;

public enum Tone { Low, Mid, High }

/// <summary>Bit genes that share one random word in uniform crossover: a binary gene, enums of 1 to 3 bits and flags.</summary>
[Genome]
public readonly ref partial struct SharedWord
{
    [Gene] public partial Tone A { get; set; }
    [Binary(Bits = 10), Gene, Domain(0, 1023)] public partial int Code { get; set; }
    [Gene] public partial Tone B { get; set; }
    [Gene] public partial bool Flag { get; set; }
    [Binary(Bits = 8), Gene, Domain(0, 255), SinglePointCrossover] public partial int Cut { get; set; }
}

/// <summary>Nothing but a GenomeSpan.</summary>
[Genome]
public readonly ref partial struct OnlyWheels
{
    [Gene(Length = 4)] public partial GenomeSpan<Wheel> Wheels { get; }
}

/// <summary>camelCase genes sized at run time, whose Shape properties have the names of the constructor's parameters.</summary>
[Genome]
public readonly ref partial struct CamelCase
{
    [Permutation, Gene(Length = Gene.Runtime)] public partial Span<int> order { get; }
    [Gene(Length = Gene.Runtime), Domain(1, 2)] public partial Span<float> speeds { get; }
}

/// <summary>Members named after C# keywords.</summary>
[Genome]
public readonly ref partial struct @struct
{
    [Gene, Domain(1, 2)] public partial ref float @event { get; }
    [Gene(MinLength = 1, MaxLength = 5), Domain(1, 2)] public partial Span<float> @class { get; }
    [Gene(Length = 9), Domain(1, 2)] public partial Span<float> @new { get; }
}

[Problem]
public sealed partial class @void
{
    [Workspace] private int[] @object() => new int[1];
    [Repair] public void @do(@struct g, int[] @is) => @is[0]++;
    [Fitness] public double @return(@struct g) => g.@event + g.@class[0] + g.@new[8];
}

/// <summary>Runs of neighbouring genes that Differential Evolution breeds with one call.</summary>
[Genome]
public readonly ref partial struct Neighbours
{
    [Gene, Domain(-1, 1)] public partial ref float X0 { get; }
    [Gene(Length = 6), Domain(-1, 1)] public partial Span<float> X1 { get; }
    [Gene, Domain(5, 9)] public partial ref float Other { get; }
    [Gene, Domain(-1, 1)] public partial ref float X2 { get; }
    [Gene(Length = 9), Domain(-1, 1)] public partial Span<float> X3 { get; }
    [Binary(Bits = 7), Gene, Domain(0, 127)] public partial int Bits0 { get; set; }
    [Gene] public partial bool Flag { get; set; }
}

public class GeneratedCodeTests
{
    [Fact]
    public void Bit_genes_of_one_word_are_crossed_independently_and_enums_move_whole()
    {
        const int trials = 20_000;
        var storage = PopulationStorage.For<SharedWord>(3);
        var a = storage.View<SharedWord>(0);
        var b = storage.View<SharedWord>(1);
        var child = storage.View<SharedWord>(2);
        (a.A, a.B, a.Flag, a.Cut) = (Tone.Mid, Tone.High, true, 7);
        (b.A, b.B, b.Flag, b.Cut) = (Tone.High, Tone.Low, false, 7); // Mid | High would be undeclared
        BitCodec.Write(a.CodeBits(storage, 0), 2, 10, 0b11111_11111);
        BitCodec.Write(a.CodeBits(storage, 1), 2, 10, 0);

        var rng = new Rng(5);
        int fromA = 0, bFromA = 0, both = 0, flags = 0;
        var bits = new int[10];
        for (int t = 0; t < trials; t++)
        {
            SharedWord.Crossover(a, b, child, ref rng);
            Assert.True(child.A is Tone.Mid or Tone.High);
            Assert.True(child.B is Tone.High or Tone.Low);
            Assert.Equal(7, child.Cut); // another operator, same word: untouched
            bool x = child.A == Tone.Mid, y = child.B == Tone.High;
            if (x) fromA++;
            if (y) bFromA++;
            if (x && y) both++;
            if (child.Flag) flags++;
            ulong code = BitCodec.Read(child.CodeBits(storage, 2), 2, 10);
            for (int i = 0; i < 10; i++) bits[i] += (int)(code >> i) & 1;
        }
        // 5 standard deviations of a fair coin.
        double tolerance = 5 * Math.Sqrt(0.25 / trials);
        Assert.Equal(0.5, fromA / (double)trials, tolerance);
        Assert.Equal(0.5, bFromA / (double)trials, tolerance);
        Assert.Equal(0.25, both / (double)trials, tolerance);
        Assert.Equal(0.5, flags / (double)trials, tolerance);
        Assert.All(bits, n => Assert.Equal(0.5, n / (double)trials, tolerance));
    }

    [Fact]
    public void A_genome_of_only_a_GenomeSpan_runs_in_differential_evolution()
    {
        var problem = new OnlyWheelsProblem();
        var de = new DifferentialEvolution<OnlyWheels>(problem, new DeOptions { PopulationSize = 20, Seed = 1 });
        double start = de.BestFitness;
        de.Run(30);
        Assert.True(de.BestFitness > start);
        foreach (var wheel in de.Best.Wheels) Assert.Equal([0, 1, 2, 3, 4], wheel.Lugs.ToArray().Order());
    }

    [Fact]
    public void With_CR_0_exactly_one_unit_changes_wherever_its_gene_is()
    {
        var storage = PopulationStorage.For<Neighbours>(5);
        var rng = new Rng(3);
        // All of the target at 0 (5 for Other), the base at the other end, equal differences: a mutated unit always differs.
        var target = storage.View<Neighbours>(0);
        var baseDonor = storage.View<Neighbours>(1);
        var trial = storage.View<Neighbours>(4);
        target.Other = 5;
        baseDonor.X0 = 1; baseDonor.X1.Fill(1); baseDonor.Other = 9; baseDonor.X2 = 1; baseDonor.X3.Fill(1); baseDonor.Flag = true;
        BitCodec.Write(storage.RecordWords(1), 0, 7, 127);

        var hits = new int[26]; // 17 of the first domain, Other, 8 bits
        for (int t = 0; t < 5000; t++)
        {
            Neighbours.DifferentialRecombine(target, baseDonor, storage.View<Neighbours>(2), storage.View<Neighbours>(3), trial, 0.5f, 0f, false, ref rng);
            float[] x = [trial.X0, .. trial.X1, trial.X2, .. trial.X3, trial.Other - 5];
            ulong word = BitCodec.Read(storage.RecordWords(4), 0, 8);
            int changed = 0;
            for (int i = 0; i < x.Length; i++) if (x[i] != 0) { hits[i]++; changed++; }
            for (int i = 0; i < 8; i++) if ((word >> i & 1) != 0) { hits[18 + i]++; changed++; }
            Assert.Equal(1, changed);
        }
        Assert.All(hits, n => Assert.InRange(n, 100, 300)); // 5000 / 26 = 192 expected
    }

    [Fact]
    public void Long_runs_are_merged_and_short_ones_are_not()
    {
        static string Genes(string type, int count) => string.Concat(Enumerable.Range(0, count).Select(i => $"[Gene, Domain(-1, 1)] public partial ref {type} X{i} {{ get; }} "));
        static int Calls(string type, int count, string method) => Run($"[Genome] public readonly ref partial struct G {{ {Genes(type, count)} }}")
            .Sources.Single().Split($"Operators.{method}<{type}>(").Length - 1;

        Assert.Equal(1, Calls("float", 8, "DifferentialTrial"));
        Assert.Equal(7, Calls("float", 7, "DifferentialTrialSingle"));
        Assert.Equal(1, Calls("double", 16, "DifferentialTrial"));
        Assert.Equal(8, Calls("double", 8, "DifferentialTrialSingle"));
    }

    [Fact]
    public void Runtime_genes_in_camelCase_get_their_lengths()
    {
        var shape = new CamelCase.Shape(orderLength: 6, speedsLength: 11);
        Assert.Equal((6, 11), (shape.orderLength, shape.speedsLength));
        Assert.Equal(4 * (6 + 11) + 4, shape.RecordSize); // padded to a multiple of 8

        var ga = new GeneticAlgorithm<CamelCase>(new CamelCaseProblem(), o => o with { PopulationSize = 20, Seed = 1 });
        ga.Run(5);
        Assert.Equal([0, 1, 2, 3, 4, 5], ga.Best.order.ToArray().Order());
        Assert.All(ga.Best.speeds.ToArray(), x => Assert.InRange(x, 1f, 2f));
    }

    [Fact]
    public void Names_that_are_keywords_work()
    {
        var ga = new GeneticAlgorithm<@struct>(new @void(), o => o with { PopulationSize = 20, Seed = 1 });
        ga.Run(5);
        ga.Best.SetclassLength(2);
        Assert.StartsWith("struct { event = ", ga.Best.ToString());
        Assert.InRange(ga.BestFitness, 3, 6);
    }

    [Theory]
    [InlineData("namespace A.@event { [Genome] public readonly ref partial struct G { [Gene, Domain(0, 1)] public partial ref float X { get; } [Fitness] public double @do() => X; } }")]
    [InlineData("public partial class @class { [Genome] public readonly ref partial struct G { [Gene, Domain(0, 1)] public partial ref float X { get; } } }")]
    [InlineData("public partial class Outer<T> where T : struct { [Genome] public readonly ref partial struct G { [Gene, Domain(0, 1)] public partial ref float X { get; } } }")]
    [InlineData("[Genome] public readonly ref partial struct G { [Gene, Domain(0, 1)] public partial ref float X { get; } [Random] void @new(ref Rng rng) => X = 1; }")]
    public void Unusual_declarations_compile_without_warnings(string source)
    {
        var result = Run(source);
        Assert.Empty(result.GeneratorDiagnostics);
        Assert.Empty(result.CompilationErrors);
        Assert.Empty(result.CompilationWarnings);
    }

    [Fact]
    public void Statements_of_an_operator_are_on_their_own_lines()
    {
        string source = Run("""
            [Genome]
            public readonly ref partial struct G
            {
                [Gene(Length = 6), Domain(-2, 2)] public partial Span<float> W { get; }
                [Gene(MaxLength = 3), Domain(0, 50)] public partial Span<int> N { get; }
                [Binary(Bits = 16), Gene, Domain(-5, 5)] public partial float B { get; set; }
                [Gene] public partial DayOfWeek Day { get; set; }
            }
            """).Sources.Single().ReplaceLineEndings("\n");
        Assert.Matches(@"\n( +)if \(u < 6\)\n\1\{\n\1    global::GA\.RealOperators\.GaussianSingle<float>\(.*;\n\1\}\n", source);
        Assert.Matches(@"\n( +)do\n\1\{\n", source);
        // At most one statement per line, apart from for loops and one-line accessors.
        Assert.DoesNotContain(source.Split('\n'), line => line.TrimStart().StartsWith("{ ", StringComparison.Ordinal));
    }
}

[Problem]
public sealed partial class OnlyWheelsProblem
{
    [Fitness]
    public double Score(OnlyWheels g)
    {
        double sum = 0;
        foreach (var wheel in g.Wheels) sum += wheel.Pressure[0] + wheel.Id;
        return sum;
    }
}

[Problem]
public sealed partial class CamelCaseProblem
{
    [Shape] public CamelCase.Shape Shape() => new(6, 11);
    [Fitness] public double Score(CamelCase g) => g.speeds[10] + g.order[5];
}

file static class Raw
{
    /// <summary>The words of a record, to read and write codes without decoding them.</summary>
    public static Span<ulong> RecordWords(this PopulationStorage storage, int index) =>
        System.Runtime.InteropServices.MemoryMarshal.Cast<byte, ulong>(storage.RecordBytes(index));

    public static Span<ulong> CodeBits(this SharedWord _, PopulationStorage storage, int index) => storage.RecordWords(index);
}
