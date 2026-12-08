namespace GA.Tests;

/// <summary>Genes of every kind that can be sized at run time, between genes of constant size.</summary>
[Genome]
public readonly ref partial struct Delivery
{
    [Gene, Domain(0, 1)] public partial ref float Slack { get; }
    [Permutation, Gene(Length = Gene.Runtime)] public partial Span<int> Order { get; }
    [Gene(Length = Gene.Runtime), Domain(5, 30)] public partial Span<float> Speeds { get; }
    [Gene(Length = Gene.Runtime), Domain(-1, 1)] public partial Span<double> Weights { get; }
    [Gene(MinLength = 1, MaxLength = Gene.Runtime), Domain(0, 99)] public partial Span<short> Stops { get; }
    [Gene(Length = Gene.Runtime)] public partial Span<Turn> Turns { get; }
    [Gene(Length = Gene.Runtime), Domain(-2, 2)] public partial Span<Waypoint> Points { get; }
}

/// <summary><see cref="Delivery"/> with the lengths of <c>new Delivery.Shape(10, 10, 3, 20, 4, 2)</c> as constants.</summary>
[Genome]
public readonly ref partial struct FixedDelivery
{
    [Gene, Domain(0, 1)] public partial ref float Slack { get; }
    [Permutation, Gene(Length = 10)] public partial Span<int> Order { get; }
    [Gene(Length = 10), Domain(5, 30)] public partial Span<float> Speeds { get; }
    [Gene(Length = 3), Domain(-1, 1)] public partial Span<double> Weights { get; }
    [Gene(MinLength = 1, MaxLength = 20), Domain(0, 99)] public partial Span<short> Stops { get; }
    [Gene(Length = 4)] public partial Span<Turn> Turns { get; }
    [Gene(Length = 2), Domain(-2, 2)] public partial Span<Waypoint> Points { get; }
}

[Problem]
public sealed partial class DeliveryProblem(int stops)
{
    [Shape]
    public Delivery.Shape Shape() => new(orderLength: stops, speedsLength: stops, weightsLength: 3, stopsMaxLength: 2 * stops, turnsLength: 4, pointsLength: 2);

    /// <summary>Wants the identity order, top speeds, weights of 0.5, <c>stops</c> stops, no slack and every turn straight.</summary>
    [Fitness(Goal.Minimize)]
    public double Cost(Delivery d)
    {
        double cost = d.Slack;
        var order = d.Order;
        for (int i = 0; i < order.Length; i++) cost += Math.Abs(order[i] - i);
        foreach (float speed in d.Speeds) cost += (30 - speed) / 25;
        foreach (double weight in d.Weights) cost += Math.Abs(weight - 0.5);
        cost += Math.Abs(d.Stops.Length - stops);
        foreach (var turn in d.Turns) cost += turn == Turn.Straight ? 0 : 1;
        foreach (var point in d.Points) cost += Math.Abs(point.X) + Math.Abs(point.Y);
        return cost;
    }
}

[Problem]
public sealed partial class FixedDeliveryProblem
{
    [Fitness(Goal.Minimize)] public double Cost(FixedDelivery d) => d.Slack;
}

/// <summary>A genome sized at run time that scores itself.</summary>
[Genome]
public readonly ref partial struct Ones
{
    [Gene(Length = Gene.Runtime), Domain(0, 1)] public partial Span<float> Values { get; }

    [Fitness]
    public float Sum()
    {
        float sum = 0;
        foreach (float v in Values) sum += v;
        return sum;
    }
}

/// <summary>Hand-written: has no CreateShape.</summary>
public sealed class ShapelessDelivery : IProblem<Delivery>
{
    public Goal Goal => Goal.Minimize;
    public void Evaluate(PopulationStorage population, Span<double> scores, int start, int end) => scores[start..end].Clear();
}

public sealed class WrongShapeDelivery : IProblem<Delivery>
{
    public Goal Goal => Goal.Minimize;
    public GenomeShape? CreateShape() => new Ones.Shape(valuesLength: 3);
    public void Evaluate(PopulationStorage population, Span<double> scores, int start, int end) => scores[start..end].Clear();
}

public class RuntimeSizedTests
{
    private static Delivery.Shape Ten => new(orderLength: 10, speedsLength: 10, weightsLength: 3, stopsMaxLength: 20, turnsLength: 4, pointsLength: 2);

    private static GeneticAlgorithm<Delivery> Engine(int stops, bool parallel = true, int seed = 1) =>
        new(new DeliveryProblem(stops), o => o with { Seed = (ulong)seed, PopulationSize = 100, Parallel = parallel });

    [Fact]
    public void Runtime_genes_follow_the_others_largest_scalar_first()
    {
        // Constant part: Slack at 0, the length of Stops at 4. Then Weights (8 bytes per item), Order, Speeds and Points
        // (4 bytes per scalar, in declaration order), Stops (2), Turns (1).
        var shape = Ten;
        Assert.Equal(8 + 3 * 8 + 10 * 4 + 10 * 4 + 2 * 8 + 20 * 2 + 4 + 4, shape.RecordSize); // padded to 8: 172 -> 176
        var storage = PopulationStorage.For<Delivery>(1, shape);
        var d = storage.View<Delivery>(0);
        Assert.Equal((10, 10, 3, 4, 2), (d.Order.Length, d.Speeds.Length, d.Weights.Length, d.Turns.Length, d.Points.Length));
        Assert.Equal(20, d.StopsMaxLength);
        Assert.Equal(0, d.Stops.Length);

        d.Slack = 1;
        d.Weights[0] = 2;
        d.Order[0] = 3;
        d.Speeds[0] = 4;
        d.Points[0] = new Waypoint(5, 6);
        d.SetStopsLength(1);
        d.Stops[0] = 7;
        d.Turns[0] = Turn.Right;
        var bytes = storage.RecordBytes(0);
        Assert.Equal(1f, BitConverter.ToSingle(bytes[0..]));
        Assert.Equal(1, BitConverter.ToInt32(bytes[4..]));
        Assert.Equal(2d, BitConverter.ToDouble(bytes[8..]));
        Assert.Equal(3, BitConverter.ToInt32(bytes[32..]));
        Assert.Equal(4f, BitConverter.ToSingle(bytes[72..]));
        Assert.Equal(5f, BitConverter.ToSingle(bytes[112..]));
        Assert.Equal(7, BitConverter.ToInt16(bytes[128..]));
        Assert.Equal((byte)Turn.Right, bytes[168]);
    }

    [Fact]
    public void The_shape_gives_the_same_counts_and_options_as_constant_lengths()
    {
        var shape = Ten;
        Assert.Equal(FixedDelivery.GeneCount, shape.GeneCount);
        var expected = FixedDelivery.RecommendedOptions;
        var actual = shape.RecommendedOptions;
        Assert.Equal(expected.PopulationSize, actual.PopulationSize);
        Assert.Equal(expected.EliteCount, actual.EliteCount);
        Assert.Equal(expected.MaxGenerations, actual.MaxGenerations);
        Assert.Equal(expected.CrossoverRate, actual.CrossoverRate);
        Assert.Equal(expected.MutationRate, actual.MutationRate);
        Assert.Equal(expected.Selection.ToString(), actual.Selection.ToString());

        // Without the [Options] defaults of a problem: the engine falls back on the shape's options.
        var ga = Engine(10);
        Assert.Equal(actual.PopulationSize, new GeneticAlgorithm<Delivery>(new DeliveryProblem(10)).PopulationSize);
        Assert.Equal(new DeliveryProblem(10).Shape().RecordSize, ga.Shape!.RecordSize);
    }

    [Fact]
    public void A_run_keeps_every_gene_valid_and_improves()
    {
        var ga = Engine(12);
        double first = ga.BestFitness;
        ga.Run(150);
        Assert.True(ga.BestFitness < first / 2, $"{first} -> {ga.BestFitness}");
        for (int i = 0; i < ga.PopulationSize; i++)
        {
            var d = ga[i];
            Assert.Equal(Enumerable.Range(0, 12), d.Order.ToArray().Order());
            Assert.All(d.Speeds.ToArray(), s => Assert.InRange(s, 5f, 30f));
            Assert.All(d.Weights.ToArray(), w => Assert.InRange(w, -1d, 1d));
            Assert.All(d.Points.ToArray(), p => { Assert.InRange(p.X, -2f, 2f); Assert.InRange(p.Y, -2f, 2f); });
            Assert.All(d.Turns.ToArray(), t => Assert.True(Enum.IsDefined(t)));
            Assert.InRange(d.Stops.Length, 1, 24);
            Assert.All(d.Stops.ToArray(), s => Assert.InRange(s, (short)0, (short)99));
            Assert.All(System.Runtime.InteropServices.MemoryMarshal.CreateSpan(ref d.Stops.GetPinnableReference(), 24)[d.Stops.Length..].ToArray(), s => Assert.Equal(0, s));
        }
    }

    [Fact]
    public void Engines_with_different_shapes_run_side_by_side()
    {
        var small = Engine(3);
        var large = Engine(40);
        small.Run(5);
        large.Run(5);
        Assert.Equal(3, small.Best.Order.Length);
        Assert.Equal(40, large.Best.Order.Length);
        Assert.Equal(80, large.Best.StopsMaxLength);
        Assert.NotEqual(small.Shape!.RecordSize, large.Shape!.RecordSize);
        Assert.Equal(40, large.SnapshotBest().Genome.Speeds.Length);
    }

    [Fact]
    public void A_seeded_run_is_the_same_in_parallel_and_sequentially()
    {
        var parallel = Engine(15, parallel: true, seed: 7);
        var serial = Engine(15, parallel: false, seed: 7);
        parallel.Run(40);
        serial.Run(40);
        Assert.Equal(serial.Scores.ToArray(), parallel.Scores.ToArray());
    }

    [Fact]
    public void Replace_copies_a_genome_of_the_same_shape()
    {
        var ga = Engine(8);
        ga.Run(20);
        var best = ga.SnapshotBest();
        ga.Replace(0, best.Genome);
        Assert.Equal(best.Genome.Order.ToArray(), ga[0].Order.ToArray());
        Assert.Equal(best.Fitness, ga.GetFitness(0));
    }

    [Fact]
    public void A_checkpoint_resumes_with_the_same_lengths_only()
    {
        var first = Engine(9, seed: 3);
        first.Run(10);
        var stream = new MemoryStream();
        first.SaveCheckpoint(stream);
        byte[] saved = stream.ToArray();

        var resumed = GeneticAlgorithm.Resume(new DeliveryProblem(9), new MemoryStream(saved), o => o with { PopulationSize = 100, Seed = 3 });
        Assert.Equal(first.Scores.ToArray(), resumed.Scores.ToArray());
        first.Run(5);
        resumed.Run(5);
        Assert.Equal(first.Scores.ToArray(), resumed.Scores.ToArray());

        Assert.Throws<InvalidDataException>(() => GeneticAlgorithm.Resume(new DeliveryProblem(10), new MemoryStream(saved), o => o with { PopulationSize = 100 }));
    }

    [Fact]
    public void A_genome_with_its_own_fitness_takes_the_shape_at_creation()
    {
        var ga = GeneticAlgorithm.Create<Ones>(new Ones.Shape(valuesLength: 25), o => o with { Seed = 1, PopulationSize = 60 });
        ga.Run(60);
        Assert.Equal(25, ga.Best.Values.Length);
        Assert.True(ga.BestFitness > 20, ga.BestFitness.ToString());

        var e = Assert.Throws<InvalidOperationException>(() => GeneticAlgorithm.Create<Ones>());
        Assert.Contains("GeneticAlgorithm.Create<Ones>(new Ones.Shape(...))", e.Message);
        Assert.Throws<ArgumentException>(() => GeneticAlgorithm.Create<Ones>(Ten));
    }

    [Fact]
    public void An_engine_needs_a_shape_of_the_right_genome()
    {
        Assert.Contains("[Shape]", Assert.Throws<InvalidOperationException>(() => new GeneticAlgorithm<Delivery>(new ShapelessDelivery())).Message);
        Assert.Throws<ArgumentException>(() => new GeneticAlgorithm<Delivery>(new WrongShapeDelivery()));
        Assert.Throws<InvalidOperationException>(() => PopulationStorage.For<Delivery>(1));
        Assert.Throws<ArgumentException>(() => PopulationStorage.For<Ones>(1, Ten));
    }

    [Fact]
    public void The_shape_checks_its_lengths()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new Delivery.Shape(0, 1, 1, 1, 1, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Delivery.Shape(1, 1, 1, 0, 1, 1)); // MaxLength below 1
        Assert.Throws<ArgumentOutOfRangeException>(() => new Delivery.Shape(1, 1, 1, 1, 1, -5));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Delivery.Shape(1, 1, 300_000_000, 1, 1, 1)); // larger than 1 GiB
    }

    [Fact]
    public void The_constant_members_of_a_sized_genome_point_to_the_shape()
    {
        Assert.Contains("Delivery.Shape.RecordSize", Assert.Throws<InvalidOperationException>(() => Delivery.RecordSize).Message);
        Assert.Throws<InvalidOperationException>(() => Delivery.GeneCount);
        Assert.Throws<InvalidOperationException>(() => Delivery.RecommendedOptions);
    }

    [Fact]
    public void Steps_do_not_allocate()
    {
        var ga = Engine(30, parallel: false);
        ga.Run(50); // JIT and tier up first
        long before = GC.GetAllocatedBytesForCurrentThread();
        ga.Run(300);
        Assert.Equal(0, (GC.GetAllocatedBytesForCurrentThread() - before) / 300);
    }

    [Fact]
    public void ToString_prints_the_runtime_genes()
    {
        var storage = PopulationStorage.For<Delivery>(1, new Delivery.Shape(2, 1, 1, 3, 1, 1));
        var d = storage.View<Delivery>(0);
        d.Order[1] = 1;
        Assert.Equal("Delivery { Slack = 0, Order = [0, 1], Speeds = [0], Weights = [0], Stops = [], Turns = [0], Points = [Waypoint { X = 0, Y = 0 }] }", d.ToString());
    }
}

public class RuntimeSizedGeneratorTests
{
    [Fact]
    public void Unsupported_genes_cannot_be_sized_at_run_time()
    {
        var result = GeneratorTests.Run("""
            [Genome] public readonly ref partial struct Child { [Gene, Domain(0, 1)] public partial ref float X { get; } }
            public record struct Mixed([Domain(0, 1)] float A, [Domain(0, 9)] int B);
            [Genome]
            public readonly ref partial struct G
            {
                [Gene(Length = Gene.Runtime)] public partial BitSet Flags { get; }
                [Gene(MinLength = Gene.Runtime, MaxLength = 5), Domain(0, 1)] public partial Span<float> A { get; }
                [Gene(Length = Gene.Runtime)] public partial GenomeSpan<Child> Children { get; }
                [Gene(Length = Gene.Runtime)] public partial Span<Mixed> Items { get; }
                [Gene(Length = Gene.Runtime), Domain(0, 1)] public partial ref float Single { get; }
                [Gene(Length = Gene.Runtime), Domain(0, 1)] public partial Span<float> Fine { get; }
            }
            """);
        var errors = result.GeneratorDiagnostics.Where(d => d.Id == "GA061").Select(d => d.GetMessage()).ToList();
        Assert.Equal(5, errors.Count);
        Assert.Contains(errors, m => m.Contains("'Flags'") && m.Contains("BitSet"));
        Assert.Contains(errors, m => m.Contains("'A'") && m.Contains("MinLength"));
        Assert.Contains(errors, m => m.Contains("'Children'") && m.Contains("nested genomes"));
        Assert.Contains(errors, m => m.Contains("'Items'") && m.Contains("structs whose fields"));
        Assert.Contains(errors, m => m.Contains("'Single'") && m.Contains("only Span genes"));
        Assert.DoesNotContain(result.GeneratorDiagnostics, d => d.Id == "GA012" || d.GetMessage().Contains("Length >= 1"));
        Assert.Empty(result.CompilationErrors);
    }

    [Fact]
    public void A_genome_sized_at_run_time_cannot_be_nested()
    {
        var result = GeneratorTests.Run("""
            [Genome] public readonly ref partial struct Child { [Gene(Length = Gene.Runtime), Domain(0, 1)] public partial Span<float> X { get; } }
            [Genome] public readonly ref partial struct Parent { [Gene] public partial Child Child { get; } }
            """);
        Assert.Contains(result.GeneratorDiagnostics, d => d.GetMessage().Contains("has genes sized at run time; such genomes cannot be nested yet"));
    }

    [Fact]
    public void A_problem_needs_one_valid_shape_method_per_sized_genome()
    {
        const string genomes = """
            [Genome] public readonly ref partial struct S { [Gene(Length = Gene.Runtime), Domain(0, 1)] public partial Span<float> X { get; } }
            [Genome] public readonly ref partial struct F { [Gene, Domain(0, 1)] public partial ref float X { get; } }
            """;
        var missing = GeneratorTests.Run(genomes + """
            [Problem] public sealed partial class P { [Fitness] public float A(S s) => s.X[0]; }
            """);
        Assert.Contains(missing.GeneratorDiagnostics, d => d.Id == "GA062" && d.GetMessage().Contains("'S'"));
        Assert.Empty(missing.CompilationErrors);

        var invalid = GeneratorTests.Run(genomes + """
            [Problem]
            public sealed partial class P
            {
                [Fitness] public float A(S s) => s.X[0];
                [Fitness] public float B(F f) => f.X;
                [Shape] public static S.Shape Static() => new(1);
                [Shape] public F Wrong() => default;
                [Shape] public S.Shape Taking(int n) => new(n);
            }
            """);
        var messages = invalid.GeneratorDiagnostics.Where(d => d.Id == "GA063").Select(d => d.GetMessage()).ToList();
        Assert.Contains(messages, m => m.Contains("'Static'") && m.Contains("instance method"));
        Assert.Contains(messages, m => m.Contains("'Wrong'") && m.Contains("must return the generated Shape"));
        Assert.Contains(messages, m => m.Contains("'Taking'") && m.Contains("no parameters"));
        Assert.DoesNotContain(invalid.GeneratorDiagnostics, d => d.Id == "GA062");

        var valid = GeneratorTests.Run(genomes + """
            [Problem]
            public sealed partial class P
            {
                [Fitness] public float A(S s) => s.X[0];
                [Shape] public S.Shape Shape() => new(xLength: 4);
            }
            """);
        Assert.Empty(valid.GeneratorDiagnostics.Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error));
        Assert.Empty(valid.CompilationErrors);
    }

    [Fact]
    public void A_shape_method_needs_a_sized_genome_that_the_problem_evaluates()
    {
        var result = GeneratorTests.Run("""
            [Genome] public readonly ref partial struct S { [Gene(Length = Gene.Runtime), Domain(0, 1)] public partial Span<float> X { get; } }
            [Genome] public readonly ref partial struct T { [Gene(Length = Gene.Runtime), Domain(0, 1)] public partial Span<float> X { get; } }
            [Problem]
            public sealed partial class P
            {
                [Fitness] public float A(S s) => s.X[0];
                [Shape] public S.Shape One() => new(1);
                [Shape] public S.Shape Two() => new(2);
                [Shape] public T.Shape Other() => new(3);
            }
            """);
        var messages = result.GeneratorDiagnostics.Where(d => d.Id == "GA063").Select(d => d.GetMessage()).ToList();
        Assert.Contains(messages, m => m.Contains("'Two'") && m.Contains("second one"));
        Assert.Contains(messages, m => m.Contains("'Other'") && m.Contains("no [Fitness] or [Evaluate] method for genome 'T'"));
        Assert.Equal(2, messages.Count);
    }

    [Fact]
    public void Genomes_without_runtime_genes_get_no_shape()
    {
        var sources = GeneratorTests.Run("""
            [Genome] public readonly ref partial struct F { [Gene(Length = 3), Domain(0, 1)] public partial Span<float> X { get; } }
            """).Sources;
        Assert.DoesNotContain(sources, s => s.Contains("class Shape") || s.Contains("__shape") || s.Contains("IsSized"));
    }

    [Fact]
    public void Layout_totals_leave_out_the_items_of_runtime_genes()
    {
        var result = GeneratorTests.Run("""
            [Genome]
            public readonly ref partial struct OnlyRuntime
            {
                [Gene(Length = Gene.Runtime), Domain(0, 1)] public partial Span<float> Values { get; }
                [Permutation, Gene(Length = Gene.Runtime)] public partial Span<int> Order { get; }
            }
            """);
        Assert.Empty(result.CompilationErrors);
        // The permutation is one unit whatever its length; the floats are counted by the Shape.
        Assert.Contains("Totals: 0 float, 0 double, 0 int, 0 bits (0 ulong words) = 1 mutable units.", result.Sources.Single());
    }
}
