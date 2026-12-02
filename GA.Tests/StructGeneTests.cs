using System.Runtime.CompilerServices;

namespace GA.Tests;

public enum Activation : byte { Relu = 1, Tanh = 7, Sigmoid = 9 }

public record struct Layer([Domain(1, 64)] int Units, [Domain(0, 0.5)] float Dropout, bool Bias, Activation Activation);

public struct Inner
{
    [Domain(-5, 5), CreepMutation(2)] public short Step;
    [Domain(10, 20)] public double Scale;
}

public struct Outer
{
    public bool On;
    public Inner Inner;
    [Domain(0, 3)] public byte Level;
    public System.Numerics.Vector2 Position;
}

/// <summary>One scalar type, but each field has its own domain.</summary>
public struct Range2
{
    [Domain(0, 1)] public float Low;
    [Domain(100, 200), GaussianMutation(0.2), BlendCrossover] public float High;
}

[Genome]
public readonly ref partial struct StructFieldsGenome
{
    [Gene(Length = 3)] public partial Span<Layer> Layers { get; }
    [Gene] public partial ref Outer Outer { get; }
    [Gene] public partial Range2 Range { get; set; }
    [Gene(Length = 2)] public partial ReadOnlySpan<Range2> Ranges { get; }
    [Gene] public partial Layer Frozen { get; set; }
    [Gene, Domain(0, 1)] public partial ref float Plain { get; }

    [Fitness]
    public float Score()
    {
        float s = Range.High;
        foreach (var l in Layers) s += l.Units + (l.Bias ? 10 : 0) + (l.Activation == Activation.Tanh ? 10 : 0) - l.Dropout;
        return s;
    }
}

public struct CustomFields
{
    [Mutation<ToMax>, Crossover<TakeB>, Domain(0, 5)] public float A;
    [Domain(0, 9)] public int B;
}

[Genome]
public readonly ref partial struct CustomFieldsGenome
{
    [Gene(Length = 2)] public partial Span<CustomFields> Items { get; }
}

[Collection("AllocationRegression")]
public class StructGeneAllocationTests
{
    [Fact]
    public void Serial_steps_with_struct_genes_do_not_allocate()
    {
        var ga = GeneticAlgorithm.Create<StructFieldsGenome>(o => o with { Seed = 1, PopulationSize = 100, Parallel = false });
        ga.Run(60);
        long before = GC.GetAllocatedBytesForCurrentThread();
        ga.Run(300);
        Assert.Equal(0, (GC.GetAllocatedBytesForCurrentThread() - before) / 300);
    }
}

public class StructGeneTests
{
    [Fact]
    public void Custom_operators_work_on_fields()
    {
        var data = new ulong[3 * CustomFieldsGenome.RecordSize / 8];
        CustomFieldsGenome At(int i) => CustomFieldsGenome.Create(ref Unsafe.As<ulong, byte>(ref data[i * CustomFieldsGenome.RecordSize / 8]));
        var rng = new Rng(1);
        for (int i = 0; i < 3; i++) CustomFieldsGenome.Randomize(At(i), ref rng);
        CustomFieldsGenome.Crossover(At(0), At(1), At(2), ref rng);
        Assert.Equal(At(1).Items[1].A, At(2).Items[1].A);
        CustomFieldsGenome.Mutate(At(2), 1f, ref rng);
        Assert.Equal(5f, At(2).Items[0].A);
        Assert.Equal(5f, At(2).Items[1].A);
    }

    private static void Check(Layer l)
    {
        Assert.InRange(l.Units, 1, 64);
        Assert.InRange(l.Dropout, 0f, 0.5f);
        Assert.True(Enum.IsDefined(l.Activation));
        bool bias = l.Bias;
        Assert.InRange(Unsafe.As<bool, byte>(ref bias), (byte)0, (byte)1);
    }

    private static void Check(Range2 r)
    {
        Assert.InRange(r.Low, 0f, 1f);
        Assert.InRange(r.High, 100f, 200f);
    }

    private static void Check(StructFieldsGenome g)
    {
        foreach (var l in g.Layers) Check(l);
        Check(g.Frozen);
        Check(g.Range);
        foreach (var r in g.Ranges) Check(r);
        Assert.InRange(g.Outer.Inner.Step, (short)-5, (short)5);
        Assert.InRange(g.Outer.Inner.Scale, 10.0, 20.0);
        Assert.InRange(g.Outer.Level, (byte)0, (byte)3);
        Assert.InRange(g.Outer.Position.X, -1f, 1f);
        Assert.InRange(g.Outer.Position.Y, -1f, 1f);
        Assert.InRange(g.Plain, 0f, 1f);
    }

    [Fact]
    public void Record_holds_the_structs_unchanged()
    {
        Assert.Equal(12, Unsafe.SizeOf<Layer>());
        // Plain 4 -> 8; 3 layers 36 -> 40; Outer 40; Range 8; Ranges 16; Frozen 12 -> 16
        Assert.Equal(40, Unsafe.SizeOf<Outer>());
        Assert.Equal(8 + 40 + 40 + 8 + 16 + 16, StructFieldsGenome.RecordSize);
        Assert.Equal(1 + 3 * 4 + 6 + 2 + 4 + 4, StructFieldsGenome.GeneCount);
    }

    [Fact]
    public void Every_field_stays_in_its_domain_and_evolves()
    {
        var ga = GeneticAlgorithm.Create<StructFieldsGenome>(o => o with { Seed = 3, PopulationSize = 200 });
        for (int generation = 0; generation < 200; generation++)
        {
            for (int i = 0; i < ga.PopulationSize; i++) Check(ga[i]);
            ga.Step();
        }
        Assert.True(ga.BestFitness > 440, $"{ga.BestFitness}"); // the optimum is 200 + 3 * 84 = 452
    }

    [Fact]
    public void Parallel_and_serial_runs_are_identical()
    {
        string Run(bool parallel)
        {
            var ga = GeneticAlgorithm.Create<StructFieldsGenome>(o => o with { Seed = 5, Parallel = parallel });
            ga.Run(50);
            return ga.Best.ToString();
        }
        Assert.Equal(Run(false), Run(true));
    }

    [Fact]
    public void Mutation_changes_every_field()
    {
        var data = new ulong[StructFieldsGenome.RecordSize / 8];
        var g = StructFieldsGenome.Create(ref Unsafe.As<ulong, byte>(ref data[0]));
        var rng = new Rng(1);
        StructFieldsGenome.Randomize(g, ref rng);
        var first = g.Layers[1];
        var outer = g.Outer;
        bool units = false, dropout = false, bias = false, activation = false, on = false, step = false, scale = false, level = false, x = false, y = false;
        for (int i = 0; i < 200; i++)
        {
            StructFieldsGenome.Mutate(g, 0.5f, ref rng);
            Check(g);
            units |= g.Layers[1].Units != first.Units;
            dropout |= g.Layers[1].Dropout != first.Dropout;
            bias |= g.Layers[1].Bias != first.Bias;
            activation |= g.Layers[1].Activation != first.Activation;
            on |= g.Outer.On != outer.On;
            step |= g.Outer.Inner.Step != outer.Inner.Step;
            scale |= g.Outer.Inner.Scale != outer.Inner.Scale;
            level |= g.Outer.Level != outer.Level;
            x |= g.Outer.Position.X != outer.Position.X;
            y |= g.Outer.Position.Y != outer.Position.Y;
        }
        Assert.True(units && dropout && bias && activation && on && step && scale && level && x && y);
    }

    private const string Mixed = "public struct M { [Domain(0, 9)] public int A; public float B; } ";

    [Theory]
    [InlineData("GA049", Mixed, "[Gene(Length = 2), Domain(0, 1)] public partial Span<M> X { get; }")]
    [InlineData("GA012", Mixed, "[Gene(Length = 2), SwapMutation] public partial Span<M> X { get; }")]
    [InlineData("GA049", "public struct M { [Domain(0, 1)] public bool A; public float B; } ", "[Gene] public partial ref M X { get; }")]
    [InlineData("GA049", "public enum N { } public struct M { public N A; public float B; } ", "[Gene] public partial ref M X { get; }")]
    [InlineData("GA006", Mixed, "[Gene] public partial Span<M> X { get; }")]
    public void Invalid_struct_genes_are_reported(string id, string type, string gene)
    {
        var result = GeneratorTests.Run(type + "[Genome] public ref partial struct G { " + gene + " }");
        Assert.Equal(id, Assert.Single(result.GeneratorDiagnostics).Id);
        Assert.Empty(result.CompilationErrors);
    }

    [Theory]
    [InlineData("public struct M { public int A; public float B; }", "domain")] // the int field has no domain
    [InlineData("public struct M { public string A; public float B; }", "string")]
    [InlineData("[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, Pack = 1)] public struct M { [Domain(0, 9)] public byte A; public float B; }", "Pack")]
    [InlineData("[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)] public struct M { [Domain(0, 9)] public byte A; public float B; }", "")]
    public void Unusable_structs_are_reported(string type, string text)
    {
        var result = GeneratorTests.Run(type + " [Genome] public ref partial struct G { [Gene(Length = 2)] public partial Span<M> X { get; } }");
        Assert.Contains(text, Assert.Single(result.GeneratorDiagnostics).GetMessage(), StringComparison.OrdinalIgnoreCase);
        Assert.Empty(result.CompilationErrors);
    }
}
