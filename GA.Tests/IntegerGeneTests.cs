namespace GA.Tests;

public record struct Rgb(byte R, byte G, byte B);

[Genome]
public readonly ref partial struct Integers
{
    [Gene, Domain(-100, 100)] public partial sbyte S8 { get; set; }
    [Gene(Length = 3), Domain(5, 255)] public partial Span<byte> U8 { get; }
    [Gene, Domain(-30000, 30000), CreepMutation(500)] public partial ref short S16 { get; }
    [Gene, Domain(0, 65535), ArithmeticCrossover] public partial ushort U16 { get; set; }
    [Gene(Length = 4), Domain(3_000_000_000, 4_000_000_000)] public partial Span<uint> U32 { get; }
    [Gene, Domain(long.MaxValue - 2, long.MaxValue)] public partial long S64 { get; set; }
    [Gene, Domain(long.MinValue, long.MinValue + 1)] public partial long Low { get; set; }
    [Gene, Domain(ulong.MaxValue - 3, ulong.MaxValue)] public partial ulong U64 { get; set; }
    [Gene(Length = 2), Domain(1, 200)] public partial Span<Rgb> Colors { get; }

    [Fitness] public double Sum() => S8 + U8[0] + S16 + U16 + U32[0] + Colors[1].B;
}

[Genome]
public readonly ref partial struct BinaryIntegers
{
    [Binary, Gene, Domain(0, 255)] public partial byte U8 { get; set; }
    [Binary(Gray = false), Gene, Domain(-128, 127)] public partial sbyte S8 { get; set; }
    [Binary, Gene, Domain(-5, 900)] public partial short S16 { get; set; }
    [Binary, Gene, Domain(10, 60000)] public partial ushort U16 { get; set; }
    [Binary, Gene, Domain(1, uint.MaxValue)] public partial uint U32 { get; set; }
    [Binary, Gene, Domain(long.MinValue, long.MaxValue)] public partial long S64 { get; set; }
    [Binary(Gray = false), Gene, Domain(3UL, ulong.MaxValue)] public partial ulong U64 { get; set; }
    [Binary(Bits = 60), Gene, Domain(-1000, 1000)] public partial long Narrow { get; set; }

    [Fitness] public double Sum() => U8 + S8 + S16;
}

public class IntegerGeneTests
{
    [Fact]
    public void Binary_integers_round_trip_exactly()
    {
        var g = PopulationStorage.For<BinaryIntegers>(1).View<BinaryIntegers>(0);
        for (int v = 0; v <= 255; v++) { g.U8 = (byte)v; Assert.Equal(v, g.U8); }
        for (int v = -128; v <= 127; v++) { g.S8 = (sbyte)v; Assert.Equal(v, g.S8); }
        for (int v = -5; v <= 900; v++) { g.S16 = (short)v; Assert.Equal(v, g.S16); }
        for (int v = 10; v <= 60000; v++) { g.U16 = (ushort)v; Assert.Equal(v, g.U16); }
        for (int v = -1000; v <= 1000; v++) { g.Narrow = v; Assert.Equal(v, g.Narrow); }
        foreach (uint v in new[] { 1u, 2u, 3_000_000_001u, uint.MaxValue - 1, uint.MaxValue }) { g.U32 = v; Assert.Equal(v, g.U32); }
        foreach (long v in new[] { long.MinValue, long.MinValue + 1, -1, 0, 1, (1L << 53) + 1, long.MaxValue - 1, long.MaxValue }) { g.S64 = v; Assert.Equal(v, g.S64); }
        foreach (ulong v in new[] { 3ul, 4ul, (1ul << 63) + 1, ulong.MaxValue - 1, ulong.MaxValue }) { g.U64 = v; Assert.Equal(v, g.U64); }
        g.U64 = 0;
        Assert.Equal(3ul, g.U64); // clamped
        Assert.Equal(255, g.U8); // the neighbours are untouched
    }

    [Theory]
    [InlineData(2, 0, 2)]
    [InlineData(3, 0, 5)]
    [InlineData(10, 0, 1000)]
    [InlineData(12, 64, 4096)]
    [InlineData(16, -1, 2)]
    [InlineData(8, -128, 127)]
    public void Binary_integer_codes_are_spread_evenly(int count, int min, int max)
    {
        var bits = new ulong[1];
        var codes = new int[max - min + 1];
        for (ulong raw = 0; raw < 1UL << count; raw++)
        {
            bits[0] = raw;
            codes[BitCodec.DecodeInteger(bits, 0, count, min, max, gray: true) - min]++;
        }
        Assert.True(codes.Min() >= 1);
        Assert.True(codes.Max() - codes.Min() <= 1);
    }

    [Fact]
    public void Too_few_bits_warn_and_stay_in_the_domain()
    {
        var result = GeneratorTests.Run("[Genome] public ref partial struct G { [Binary(Bits = 4), Gene, Domain(0, 100)] public partial int X { get; set; } }");
        Assert.Equal("GA054", Assert.Single(result.GeneratorDiagnostics).Id);
        Assert.Empty(result.CompilationErrors);
        result = GeneratorTests.Run("[Genome] public ref partial struct G { [Binary(Bits = 7), Gene, Domain(0, 100)] public partial int X { get; set; } }");
        Assert.Empty(result.GeneratorDiagnostics);

        var bits = new ulong[1];
        for (int v = 0; v <= 100; v++)
        {
            BitCodec.EncodeInteger(bits, 0, 4, 0, 100, false, v);
            Assert.InRange(BitCodec.DecodeInteger(bits, 0, 4, 0, 100, false), Math.Max(0, v - 7), Math.Min(100, v + 7));
        }
    }

    [Fact]
    public void Integer_bounds_are_reported_with_all_digits()
    {
        var result = GeneratorTests.Run("[Genome] public ref partial struct G { [Gene, Domain(long.MaxValue, long.MaxValue - 1)] public partial long X { get; set; } }");
        Assert.Contains("[9223372036854775807, 9223372036854775806]", Assert.Single(result.GeneratorDiagnostics).GetMessage());
    }

    [Fact]
    public void Record_is_packed_by_size()
    {
        // 3 x 8 + 4 x 4 + 2 x 2 + (1 + 3 + 6) = 54, padded to 56.
        Assert.Equal(56, Integers.RecordSize);
        Assert.Equal(1 + 3 + 1 + 1 + 4 + 3 + 6, Integers.GeneCount);
    }

    [Fact]
    public void Every_type_stays_in_its_exact_domain_and_varies()
    {
        var ga = GeneticAlgorithm.Create<Integers>(o => o with { Seed = 2, PopulationSize = 300, MutationRate = Rate.Fixed(0.3f) });
        var longs = new HashSet<long>();
        var ulongs = new HashSet<ulong>();
        for (int generation = 0; generation < 30; generation++)
        {
            for (int i = 0; i < ga.PopulationSize; i++)
            {
                var g = ga[i];
                Assert.InRange(g.S8, (sbyte)-100, (sbyte)100);
                foreach (byte b in g.U8) Assert.InRange(b, (byte)5, (byte)255);
                Assert.InRange(g.S16, (short)-30000, (short)30000);
                foreach (uint u in g.U32) Assert.InRange(u, 3_000_000_000u, 4_000_000_000u);
                Assert.InRange(g.S64, long.MaxValue - 2, long.MaxValue);
                Assert.InRange(g.Low, long.MinValue, long.MinValue + 1);
                Assert.InRange(g.U64, ulong.MaxValue - 3, ulong.MaxValue);
                foreach (var c in g.Colors) Assert.InRange(c.G, (byte)1, (byte)200);
                longs.Add(g.S64);
                ulongs.Add(g.U64);
            }
            ga.Step();
        }
        Assert.Equal(3, longs.Count);
        Assert.Equal(4, ulongs.Count);
    }

    [Theory]
    [InlineData("GA028", "[Gene, Domain(0, 256)] public partial byte X { get; set; }")]
    [InlineData("GA028", "[Gene, Domain(-1, 5)] public partial uint X { get; set; }")]
    [InlineData("GA028", "[Gene, Domain(0UL, 9223372036854775808UL)] public partial long X { get; set; }")]
    [InlineData("GA028", "[Gene, Domain(0.0, 18446744073709551616.0)] public partial ulong X { get; set; }")]
    [InlineData("GA009", "[Gene, Domain(long.MaxValue, long.MaxValue - 1)] public partial long X { get; set; }")]
    [InlineData("GA033", "[Gene] public partial byte X { get; set; }")]
    [InlineData("GA008", "[Binary(Bits = 65), Gene, Domain(0, 5)] public partial long X { get; set; }")]
    [InlineData("GA008", "[Binary(Bits = 53), Gene, Domain(0, 5)] public partial uint X { get; set; }")]
    [InlineData("GA007", "[Gene] public partial char X { get; set; }")]
    public void Invalid_integer_genes_are_reported(string id, string gene)
    {
        var result = GeneratorTests.Run("[Genome] public ref partial struct G { " + gene + " }");
        Assert.Equal(id, Assert.Single(result.GeneratorDiagnostics).Id);
    }
}
