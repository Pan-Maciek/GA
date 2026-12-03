namespace GA.Tests;

[Genome]
public readonly ref partial struct Flags
{
    [Gene] public partial bool First { get; set; }
    [Gene(Length = 70)] public partial BitSet Many { get; }
    [Gene] public partial Direction Heading { get; set; }
    [Gene(Length = 300), TwoPointCrossover] public partial BitSet Wide { get; }
    [Gene] public partial bool Last { get; set; }

    [Fitness] public float Ones() => Many.CountSet() + Wide.CountSet() + (First ? 1 : 0) + (Last ? 1 : 0);
}

public class BitSetTests
{
    [Fact]
    public void Layout_packs_bools_and_aligns_sets()
    {
        // First, Heading, Last: 4 bits in word 0; Many: 2 words; Wide: 5 words.
        Assert.Equal(8 * 8, Flags.RecordSize);
        Assert.Equal(1 + 70 + 1 + 300 + 1, Flags.GeneCount);
    }

    [Fact]
    public void Accessors_touch_only_their_own_bits()
    {
        var storage = PopulationStorage.For<Flags>(1);
        var g = storage.View<Flags>(0);
        g.Last = true;
        g.Heading = Direction.West;
        g.Many.Set(69, true);
        var wide = g.Wide;
        wide[299] = true;
        wide.Flip(64);
        Assert.False(g.First);
        Assert.True(g.Last);
        Assert.Equal(Direction.West, g.Heading);
        Assert.Equal(1, g.Many.CountSet());
        Assert.True(g.Wide[299] && g.Wide[64]);
        Assert.Equal(2, g.Wide.CountSet());
        g.Last = false;
        wide[299] = false;
        Assert.False(g.Last || g.Wide[299]);
        Assert.Equal(Direction.West, g.Heading);
        Assert.Contains("First = False, Many = 000", g.ToString());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(63)]
    [InlineData(64)]
    [InlineData(65)]
    [InlineData(1000)]
    public void Operations_match_a_bool_array(int length)
    {
        var random = new Random(length);
        ulong[] wa = new ulong[(length + 63) / 64], wb = new ulong[wa.Length];
        var a = new BitSet(ref wa[0], length);
        var b = new BitSet(ref wb[0], length);
        bool[] ea = new bool[length], eb = new bool[length];
        for (int i = 0; i < length; i++)
        {
            a[i] = ea[i] = random.Next(2) == 0;
            b[i] = eb[i] = random.Next(2) == 0;
        }

        void Check(BitSet set, Func<int, bool> expected)
        {
            var indices = new List<int>();
            foreach (int i in set.SetBits) indices.Add(i);
            Assert.Equal(Enumerable.Range(0, length).Where(expected), indices);
            Assert.Equal(indices.Count, set.CountSet());
        }

        Check(a, i => ea[i]);
        a.Xor(b);
        Check(a, i => ea[i] ^ eb[i]);
        a.Or(b);
        Check(a, i => ea[i] || eb[i]);
        a.And(b);
        Check(a, i => eb[i]);
        a.Clear();
        Check(a, _ => false);
    }

    [Fact]
    public void Bounds_and_lengths_are_checked()
    {
        ulong[] words = new ulong[2];
        Assert.Throws<IndexOutOfRangeException>(() => new BitSet(ref words[0], 70)[70]);
        Assert.Throws<IndexOutOfRangeException>(() => new BitSet(ref words[0], 70).Set(-1, true));
        Assert.Throws<IndexOutOfRangeException>(() => new BitSet(ref words[0], 70).Flip(70));
        Assert.Throws<ArgumentException>(() => new BitSet(ref words[0], 70).Or(new BitSet(ref words[0], 64)));
    }

    [Fact]
    public void Evolution_works_and_unused_bits_stay_zero()
    {
        GeneticAlgorithm<Flags> Run(bool parallel)
        {
            var ga = GeneticAlgorithm.Create<Flags>(o => o with { Seed = 5, PopulationSize = 200, Parallel = parallel });
            ga.Run(150);
            return ga;
        }
        var ga = Run(true);
        Assert.Equal(ga.Scores.ToArray(), Run(false).Scores.ToArray());
        Assert.True(ga.BestFitness > 300, $"best {ga.BestFitness} of 372");
        for (int i = 0; i < ga.PopulationSize; i++)
        {
            Assert.Equal(0ul, ga[i].Many.Words[1] >> (70 - 64));
            Assert.Equal(0ul, ga[i].Wide.Words[4] >> (300 - 256));
        }
    }

    [Theory]
    [InlineData("[Binary, Gene] public partial bool X { get; set; }")]
    [InlineData("[Gene, Domain(0, 1)] public partial bool X { get; set; }")]
    [InlineData("[Gene] public partial ref bool X { get; }")]
    [InlineData("[Gene(Length = 3)] public partial bool X { get; set; }")]
    [InlineData("[Gene(Length = 3)] public partial Span<bool> X { get; }")]
    [InlineData("[Gene] public partial BitSet X { get; }")]
    [InlineData("[Gene(Length = 3)] public partial BitSet X { get; set; }")]
    public void Invalid_bool_genes_are_reported(string gene)
    {
        var result = GeneratorTests.Run("[Genome] public ref partial struct G { " + gene + " }");
        Assert.Equal("GA048", Assert.Single(result.GeneratorDiagnostics).Id);
    }

    [Fact]
    public void Get_only_bool_compiles()
    {
        var result = GeneratorTests.Run("[Genome] public readonly ref partial struct G { [Gene] public partial bool X { get; } }");
        Assert.Empty(result.GeneratorDiagnostics);
        Assert.Empty(result.CompilationErrors);
    }
}
