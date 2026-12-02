namespace GA.Tests;

public enum Worker : byte { Ann = 1, Bob = 5, Cat = 200, Dan = Bob }

[Genome]
public readonly ref partial struct Assignment
{
    [Gene(Length = 50)] public partial Span<Worker> Tasks { get; }
    [Gene(Length = 3), TwoPointCrossover] public partial ReadOnlySpan<Sparse> Few { get; }

    [Fitness]
    public float Cats()
    {
        int n = 0;
        foreach (var w in Tasks) if (w == Worker.Cat) n++;
        return n;
    }
}

public class EnumSpanTests
{
    [Fact]
    public void Items_are_stored_as_the_underlying_type()
    {
        Assert.Equal(3 * 8 + 56, Assignment.RecordSize); // 3 longs, 50 bytes padded to 56
        Assert.Equal(53, Assignment.GeneCount);
    }

    [Fact]
    public void Evolution_only_produces_declared_values()
    {
        var ga = GeneticAlgorithm.Create<Assignment>(o => o with { Seed = 1, PopulationSize = 200 });
        for (int generation = 0; generation < 200; generation++)
        {
            for (int i = 0; i < ga.PopulationSize; i++)
            {
                foreach (var w in ga[i].Tasks) Assert.True(Enum.IsDefined(w));
                foreach (var s in ga[i].Few) Assert.True(Enum.IsDefined(s));
            }
            ga.Step();
        }
        Assert.Equal(50, ga.BestFitness);
    }

    [Theory]
    [InlineData(3)]   // one test per item
    [InlineData(64)]  // geometric skip
    public void Reset_picks_each_other_value_equally_often(int length)
    {
        Worker[] values = [Worker.Ann, Worker.Bob, Worker.Cat];
        var counts = new Dictionary<(Worker, Worker), int>();
        var rng = new Rng(1);
        var genes = new Worker[length];
        int resets = 0;
        while (resets < 60_000)
        {
            for (int i = 0; i < length; i++) genes[i] = values[i % 3];
            EnumOperators.Reset<Worker>(genes, values, 1f, ref rng);
            for (int i = 0; i < length; i++, resets++)
                counts[(values[i % 3], genes[i])] = counts.GetValueOrDefault((values[i % 3], genes[i])) + 1;
        }
        Assert.Equal(6, counts.Count);
        Assert.All(counts, c => Assert.NotEqual(c.Key.Item1, c.Key.Item2));
        Assert.All(counts.Values, n => Assert.InRange(n, resets / 6 * 0.95, resets / 6 * 1.05));
    }

    [Theory]
    [InlineData("GA034", "[Gene(Length = 3), Domain(0, 1)] public partial Span<E> X { get; }")]
    [InlineData("GA006", "[Gene] public partial Span<E> X { get; }")]
    [InlineData("GA012", "[Gene(Length = 3), SwapMutation] public partial Span<E> X { get; }")]
    public void Invalid_enum_spans_are_reported(string id, string gene)
    {
        var result = GeneratorTests.Run("public enum E { A, B } [Genome] public ref partial struct G { " + gene + " }");
        Assert.Equal(id, Assert.Single(result.GeneratorDiagnostics).Id);
    }
}
