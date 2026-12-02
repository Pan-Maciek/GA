using System.Runtime.CompilerServices;

namespace GA.Tests;

public record struct Dot(float X, float Y);

[InlineArray(3)] public struct Dots { private Dot _first; }

public struct Shape { public float Alpha; public Dots Dots; }

/// <summary>The domain is on the item, so the array is bred as a struct with its own fields.</summary>
[InlineArray(4)] public struct Digits { [Domain(5, 9)] private byte _first; }

[InlineArray(5)] public struct Switches { private bool _first; }

[InlineArray(2)] public struct LayerPair { private Layer _first; }

public struct MixedArrays
{
    public bool On;
    [Domain(2, 3)] public Dots Dots;
    public Digits Digits;
    public Switches Switches;
    public LayerPair Layers;
}

[Genome]
public readonly ref partial struct InlineArrayGenome
{
    [Gene(Length = 4), Domain(0, 1), UniformCrossover] public partial Span<Shape> Shapes { get; }
    [Gene, Domain(-2, -1)] public partial ref Dots Direct { get; }
    [Gene(Length = 2)] public partial Span<MixedArrays> Mixed { get; }

    [Fitness]
    public float Score() => Shapes[3].Dots[2].Y + Mixed[1].Layers[1].Units;
}

public class InlineArrayTests
{
    private static InlineArrayGenome At(ulong[] data, int i) =>
        InlineArrayGenome.Create(ref Unsafe.As<ulong, byte>(ref data[i * InlineArrayGenome.RecordSize / 8]));

    private static void Check(InlineArrayGenome g)
    {
        foreach (var shape in g.Shapes)
        {
            Assert.InRange(shape.Alpha, 0f, 1f);
            foreach (var dot in shape.Dots) Assert.InRange(dot.X + dot.Y, 0f, 2f);
        }
        foreach (var dot in g.Direct) Assert.True(dot is { X: >= -2 and <= -1, Y: >= -2 and <= -1 });
        foreach (var m in g.Mixed)
        {
            foreach (var dot in m.Dots) Assert.True(dot is { X: >= 2 and <= 3, Y: >= 2 and <= 3 });
            foreach (byte digit in m.Digits) Assert.InRange(digit, (byte)5, (byte)9);
            foreach (bool b in m.Switches)
            {
                bool copy = b;
                Assert.InRange(Unsafe.As<bool, byte>(ref copy), (byte)0, (byte)1);
            }
            foreach (var layer in m.Layers)
            {
                Assert.InRange(layer.Units, 1, 64);
                Assert.InRange(layer.Dropout, 0f, 0.5f);
                Assert.True(Enum.IsDefined(layer.Activation));
            }
        }
    }

    [Fact]
    public void Every_item_counts()
    {
        Assert.Equal(4 * 7 + 6 + 2 * (1 + 6 + 4 + 5 + 2 * 4), InlineArrayGenome.GeneCount);
        Assert.Equal(4 * 28 + 24 + 2 * Unsafe.SizeOf<MixedArrays>(), InlineArrayGenome.RecordSize);
    }

    [Fact]
    public void Every_item_stays_in_its_domain_and_evolves()
    {
        var ga = GeneticAlgorithm.Create<InlineArrayGenome>(o => o with { Seed = 1, PopulationSize = 100 });
        for (int generation = 0; generation < 100; generation++)
        {
            for (int i = 0; i < ga.PopulationSize; i++) Check(ga[i]);
            ga.Step();
        }
        Assert.True(ga.BestFitness > 64);
    }

    [Fact]
    public void Operators_reach_the_last_item()
    {
        var data = new ulong[3 * InlineArrayGenome.RecordSize / 8];
        var rng = new Rng(1);
        for (int i = 0; i < 3; i++) InlineArrayGenome.Randomize(At(data, i), ref rng);
        bool dot = false, digit = false, flag = false, units = false, fromB = false;
        for (int i = 0; i < 200; i++)
        {
            InlineArrayGenome.Crossover(At(data, 0), At(data, 1), At(data, 2), ref rng);
            // Shapes have one domain for all scalars, so a whole shape comes from one parent.
            for (int k = 0; k < 4; k++)
            {
                int parent = At(data, 2).Shapes[k].Alpha == At(data, 0).Shapes[k].Alpha ? 0 : 1;
                for (int d = 0; d < 3; d++) Assert.Equal(At(data, parent).Shapes[k].Dots[d], At(data, 2).Shapes[k].Dots[d]);
                fromB |= parent == 1;
            }
            var before = At(data, 2).Mixed[1];
            InlineArrayGenome.Mutate(At(data, 2), 0.5f, ref rng);
            Check(At(data, 2));
            var after = At(data, 2).Mixed[1];
            dot |= before.Dots[2] != after.Dots[2];
            digit |= before.Digits[3] != after.Digits[3];
            flag |= before.Switches[4] != after.Switches[4];
            units |= before.Layers[1].Units != after.Layers[1].Units;
        }
        Assert.True(dot && digit && flag && units && fromB);
    }

    [Fact]
    public void Too_many_items_with_own_fields_are_reported()
    {
        var result = GeneratorTests.Run("""
            public struct M { [Domain(0, 9)] public int A; public float B; }
            [System.Runtime.CompilerServices.InlineArray(1000)] public struct Many { private M _first; }
            [Genome] public ref partial struct G { [Gene] public partial ref Many X { get; } }
            """);
        Assert.Equal("GA049", Assert.Single(result.GeneratorDiagnostics).Id);
        Assert.Empty(result.CompilationErrors);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("\"x\"")]
    [InlineData("")]
    public void Broken_inline_arrays_do_not_crash_the_generator(string length)
    {
        var result = GeneratorTests.Run(
            $"[System.Runtime.CompilerServices.InlineArray({length})] public struct S {{ private float _e; }}" +
            "[Genome] public ref partial struct G { [Gene] public partial ref S X { get; } }");
        Assert.NotEmpty(result.CompilationErrors);
    }
}
