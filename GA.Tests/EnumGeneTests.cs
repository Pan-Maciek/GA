namespace GA.Tests;

public class EnumGeneTests
{
    [Fact]
    public void Enum_genes_use_the_fewest_bits_that_fit_their_values()
    {
        // Direction: 4 values -> 2 bits; Sparse: 3 distinct values (Alias = B) -> 2 bits; Single: 1 bit.
        // 5 bits (one word, 8 B) + 1 int (4 B) = 12 B, padded to 16; each enum gene is one mutable unit.
        Assert.Equal(16, EnumGenome.RecordSize);
        Assert.Equal(3 + 1, EnumGenome.GeneCount);
    }

    [Fact]
    public void Enum_genes_round_trip_every_declared_value()
    {
        var storage = PopulationStorage.For<EnumGenome>(1);
        var g = storage.View<EnumGenome>(0);
        foreach (var d in Enum.GetValues<Direction>())
        {
            g.Heading = d;
            Assert.Equal(d, g.Heading);
        }
        foreach (var s in Enum.GetValues<Sparse>())
        {
            g.Kind = s;
            Assert.Equal(s, g.Kind);
        }
        Assert.Equal(Direction.West, g.Heading); // writing Kind leaves the neighbouring gene alone
        Assert.Throws<ArgumentOutOfRangeException>(() => storage.View<EnumGenome>(0).Kind = (Sparse)42);
    }

    [Fact]
    public void Operators_only_produce_declared_values()
    {
        const int n = 200;
        var storage = PopulationStorage.For<EnumGenome>(n);
        var headings = new HashSet<Direction>();
        var kinds = new HashSet<Sparse>();
        for (int i = 0; i < n; i++)
        {
            var rng = new Rng(7, 0, (ulong)i);
            var g = storage.View<EnumGenome>(i);
            EnumGenome.Randomize(g, ref rng);
            EnumGenome.Mutate(g, 1f, ref rng); // every enum gene mutates
            if (i > 0) EnumGenome.Crossover(storage.View<EnumGenome>(i - 1), g, g, ref rng);
            Assert.True(Enum.IsDefined(g.Heading));
            Assert.True(Enum.IsDefined(g.Kind));
            Assert.Equal(Single.Only, g.One);
            headings.Add(g.Heading);
            kinds.Add(g.Kind);
        }
        Assert.Equal(4, headings.Count);
        Assert.Equal(3, kinds.Count);
    }

    [Fact]
    public void Mutation_always_changes_the_value()
    {
        var storage = PopulationStorage.For<EnumGenome>(1);
        var g = storage.View<EnumGenome>(0);
        var rng = new Rng(1);
        for (int i = 0; i < 100; i++)
        {
            var before = g.Heading;
            EnumGenome.Mutate(g, 1f, ref rng);
            Assert.NotEqual(before, g.Heading);
        }
    }

    [Fact]
    public void Crossover_takes_whole_values_from_the_parents()
    {
        var storage = PopulationStorage.For<EnumGenome>(3);
        var a = storage.View<EnumGenome>(0);
        var b = storage.View<EnumGenome>(1);
        var child = storage.View<EnumGenome>(2);
        a.Heading = Direction.East;  // index 01
        b.Heading = Direction.South; // index 10: a bitwise mix could give North (00) or West (11)
        var rng = new Rng(3);
        for (int i = 0; i < 100; i++)
        {
            EnumGenome.Crossover(a, b, child, ref rng);
            Assert.Contains(child.Heading, new[] { Direction.East, Direction.South });
        }
    }

    [Fact]
    public void GA_finds_the_best_enum_values()
    {
        var ga = GeneticAlgorithm.Create<EnumGenome>(o => o with { Seed = 5 });
        ga.Run(stop: g => g.BestFitness >= 5);
        Assert.Equal(5, ga.BestFitness);
        Assert.Equal(Direction.West, ga.Best.Heading);
        Assert.Equal(Sparse.@class, ga.Best.Kind);
        Assert.Contains("Heading = West", ga.Best.ToString());
    }
}
