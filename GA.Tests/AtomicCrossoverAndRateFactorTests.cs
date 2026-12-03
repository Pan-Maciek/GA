using System.Numerics;

namespace GA.Tests;

public record struct Pt(float X, float Y);
public record struct Seg(Pt A, Pt B);
public record struct IPair(int A, int B);

[Genome]
public readonly ref partial struct AtomicUniform
{
    [Gene(Length = 40), Domain(-100, 100), UniformCrossover] public partial Span<Pt> Points { get; }
    [Gene, Domain(-100, 100), UniformCrossover] public partial Pt One { get; set; }
    [Gene(Length = 40), Domain(-100, 100), UniformCrossover] public partial Span<Seg> Nested { get; }
    [Gene(Length = 40), Domain(-100, 100)] public partial Span<IPair> Ints { get; } // integer default: uniform
}

[Genome]
public readonly ref partial struct AtomicSingle
{
    [Gene(Length = 40), Domain(-100, 100), SinglePointCrossover] public partial Span<Pt> Points { get; }
    [Gene(Length = 40), Domain(-100, 100), SinglePointCrossover] public partial Span<Seg> Nested { get; }
}

[Genome]
public readonly ref partial struct AtomicTwo
{
    [Gene(Length = 40), Domain(-100, 100), TwoPointCrossover] public partial Span<Pt> Points { get; }
    [Gene(Length = 40), Domain(-100, 100), TwoPointCrossover] public partial Span<Seg> Nested { get; }
}

[Genome]
public readonly ref partial struct PerScalarGenome
{
    [Gene(Length = 40), Domain(-100, 100), UniformCrossover(PerScalar = true)] public partial Span<Pt> U { get; }
    [Gene(Length = 40), Domain(-100, 100), SinglePointCrossover(PerScalar = true)] public partial Span<Pt> S { get; }
    [Gene(Length = 40), Domain(-100, 100), TwoPointCrossover(PerScalar = true)] public partial Span<Pt> T { get; }
}

public struct RateEcho : IMutation<float>
{
    public static void Mutate(Span<float> genes, float min, float max, float rate, ref Rng rng) => genes[0] = rate;
}

public enum Colour { Red, Green, Blue }

[Genome]
public readonly ref partial struct FactorGenome
{
    [Gene(MutationRateFactor = 0.5), Domain(-1, 1), GaussianMutation(0.1)] public partial ref float Real { get; }
    [Gene(MutationRateFactor = 4), Domain(0, 1000), CreepMutation(1)] public partial ref int Int { get; }
    [Gene(MutationRateFactor = 2)] public partial Colour Colour { get; set; }
    [Binary(Bits = 16, Gray = false), Gene(MutationRateFactor = 0.5), Domain(0, 65535)] public partial int BitsLow { get; set; }
    [Binary(Bits = 16, Gray = false), Gene(MutationRateFactor = 4), Domain(0, 65535)] public partial int BitsHigh { get; set; }
    [Gene(MutationRateFactor = 3), Domain(-1, 1), Mutation<RateEcho>] public partial ref float Echo { get; }
}

[Genome]
public readonly ref partial struct FrozenGenome
{
    [Gene(MutationRateFactor = 0), Domain(-1, 1), UniformCrossover] public partial ref float Real { get; }
    [Gene(Length = 30, MutationRateFactor = 0), Domain(-1, 1)] public partial Span<float> Many { get; }
    [Gene(MutationRateFactor = 0), Domain(0, 100)] public partial ref int Int { get; }
    [Gene(MutationRateFactor = 0)] public partial Colour Colour { get; set; }
    [Binary(Bits = 16, Gray = false), Gene(MutationRateFactor = 0), Domain(0, 65535)] public partial int Frozen { get; set; }
    [Binary(Bits = 16, Gray = false), Gene, Domain(0, 65535)] public partial int Free { get; set; }
    [Gene(MutationRateFactor = 0), Domain(-1, 1), Mutation<RateEcho>] public partial ref float Echo { get; }
}

[Genome]
public readonly ref partial struct SkipFactorGenome
{
    [Gene(Length = 20, MutationRateFactor = 3), Domain(-1, 1)] public partial Span<float> Big { get; }
    [Gene(Length = 20, MutationRateFactor = 3), Domain(-1, 1)] public partial Span<double> Big2 { get; }
    [Gene(Length = 20), Domain(-1, 1)] public partial Span<float> Plain { get; }
    [Binary(Bits = 20), Gene(MutationRateFactor = 0.25), Domain(0, 1)] public partial float B1 { get; set; }
    [Binary(Bits = 20), Gene(MutationRateFactor = 0.25), Domain(0, 1)] public partial float B2 { get; set; }
    [Binary(Bits = 4), Gene(MutationRateFactor = 5), Domain(0, 1)] public partial float Small { get; set; }
    [Gene(MutationRateFactor = 2)] public partial Colour Colour { get; set; }
}

public class AtomicCrossoverTests
{
    private const int Trials = 300;

    private static void Fill(Span<Pt> a, Span<Pt> b)
    {
        for (int i = 0; i < a.Length; i++)
        {
            a[i] = new Pt(i + 1, i + 1);
            b[i] = new Pt(-(i + 1), -(i + 1));
        }
    }

    private static void Fill(Span<Seg> a, Span<Seg> b)
    {
        for (int i = 0; i < a.Length; i++)
        {
            a[i] = new Seg(new Pt(i + 1, i + 1), new Pt(i + 1, i + 1));
            b[i] = new Seg(new Pt(-(i + 1), -(i + 1)), new Pt(-(i + 1), -(i + 1)));
        }
    }

    private static bool Whole(Pt p) => Math.Sign(p.X) == Math.Sign(p.Y);
    private static bool Whole(Seg s) => Whole(s.A) && Whole(s.B) && Math.Sign(s.A.X) == Math.Sign(s.B.X);

    /// <summary>Both parents have same-signed scalars per item; a child item with mixed signs mixed parents.</summary>
    private static (bool AllWhole, bool SawA, bool SawB) Inspect(ReadOnlySpan<Pt> child)
    {
        bool whole = true, a = false, b = false;
        foreach (var p in child) { whole &= Whole(p); a |= p.X > 0; b |= p.X < 0; }
        return (whole, a, b);
    }

    [Fact]
    public void Uniform_moves_whole_items_including_nested_structs_and_int_defaults()
    {
        var storage = PopulationStorage.For<AtomicUniform>(3);
        bool both = false;
        for (int t = 0; t < Trials; t++)
        {
            var a = storage.View<AtomicUniform>(0); var b = storage.View<AtomicUniform>(1); var c = storage.View<AtomicUniform>(2);
            Fill(a.Points, b.Points); Fill(a.Nested, b.Nested);
            a.One = new Pt(1, 1); b.One = new Pt(-1, -1);
            for (int i = 0; i < 40; i++) { a.Ints[i] = new IPair(i + 1, i + 1); b.Ints[i] = new IPair(-(i + 1), -(i + 1)); }
            var rng = new Rng(11, 0, (ulong)t);
            AtomicUniform.Crossover(a, b, c, ref rng);
            Assert.All(c.Points.ToArray(), p => Assert.True(Whole(p)));
            Assert.All(c.Nested.ToArray(), s => Assert.True(Whole(s)));
            Assert.True(Whole(c.One));
            Assert.All(c.Ints.ToArray(), p => Assert.Equal(Math.Sign(p.A), Math.Sign(p.B)));
            var (_, sa, sb) = Inspect(c.Points);
            both |= sa && sb;
        }
        Assert.True(both); // items still come from both parents
    }

    [Fact]
    public void Single_point_cuts_only_between_items()
    {
        var storage = PopulationStorage.For<AtomicSingle>(3);
        bool both = false;
        for (int t = 0; t < Trials; t++)
        {
            var a = storage.View<AtomicSingle>(0); var b = storage.View<AtomicSingle>(1); var c = storage.View<AtomicSingle>(2);
            Fill(a.Points, b.Points); Fill(a.Nested, b.Nested);
            var rng = new Rng(12, 0, (ulong)t);
            AtomicSingle.Crossover(a, b, c, ref rng);
            Assert.All(c.Points.ToArray(), p => Assert.True(Whole(p)));
            Assert.All(c.Nested.ToArray(), s => Assert.True(Whole(s)));
            both |= Inspect(c.Points) is { SawA: true, SawB: true };
        }
        Assert.True(both);
    }

    [Fact]
    public void Two_point_cuts_only_between_items()
    {
        var storage = PopulationStorage.For<AtomicTwo>(3);
        bool both = false;
        for (int t = 0; t < Trials; t++)
        {
            var a = storage.View<AtomicTwo>(0); var b = storage.View<AtomicTwo>(1); var c = storage.View<AtomicTwo>(2);
            Fill(a.Points, b.Points); Fill(a.Nested, b.Nested);
            var rng = new Rng(13, 0, (ulong)t);
            AtomicTwo.Crossover(a, b, c, ref rng);
            Assert.All(c.Points.ToArray(), p => Assert.True(Whole(p)));
            Assert.All(c.Nested.ToArray(), s => Assert.True(Whole(s)));
            both |= Inspect(c.Points) is { SawA: true, SawB: true };
        }
        Assert.True(both);
    }

    [Fact]
    public void PerScalar_true_still_mixes_scalars_of_one_item()
    {
        var storage = PopulationStorage.For<PerScalarGenome>(3);
        bool u = false, s = false, tw = false;
        for (int t = 0; t < Trials; t++)
        {
            var a = storage.View<PerScalarGenome>(0); var b = storage.View<PerScalarGenome>(1); var c = storage.View<PerScalarGenome>(2);
            Fill(a.U, b.U); Fill(a.S, b.S); Fill(a.T, b.T);
            var rng = new Rng(14, 0, (ulong)t);
            PerScalarGenome.Crossover(a, b, c, ref rng);
            u |= !Inspect(c.U).AllWhole;
            s |= !Inspect(c.S).AllWhole;
            tw |= !Inspect(c.T).AllWhole;
        }
        Assert.True(u); Assert.True(s); Assert.True(tw);
    }
}

public class MutationRateFactorTests
{
    private const float Rate = 0.1f;

    [Fact]
    public void Factor_scales_the_rate_of_every_gene_kind()
    {
        const int n = 20000;
        var storage = PopulationStorage.For<FactorGenome>(1);
        int real = 0, integer = 0, colour = 0, lowFlips = 0, highFlips = 0;
        double echo = 0;
        for (int t = 0; t < n; t++)
        {
            var g = storage.View<FactorGenome>(0);
            g.Real = 0; g.Int = 500; g.Colour = Colour.Red; g.BitsLow = 0; g.BitsHigh = 0;
            var rng = new Rng(21, 0, (ulong)t);
            FactorGenome.Mutate(g, Rate, ref rng);
            if (g.Real != 0) real++;
            if (g.Int != 500) integer++;
            if (g.Colour != Colour.Red) colour++;
            lowFlips += BitOperations.PopCount((uint)g.BitsLow);
            highFlips += BitOperations.PopCount((uint)g.BitsHigh);
            echo = g.Echo;
        }
        Assert.InRange(real / (double)n, 0.05 - 0.01, 0.05 + 0.01);        // 0.5 x 0.1
        Assert.InRange(integer / (double)n, 0.40 - 0.015, 0.40 + 0.015);   // 4 x 0.1
        Assert.InRange(colour / (double)n, 0.20 - 0.012, 0.20 + 0.012);    // 2 x 0.1
        Assert.InRange(lowFlips / (16.0 * n), 0.05 - 0.004, 0.05 + 0.004);
        Assert.InRange(highFlips / (16.0 * n), 0.40 - 0.004, 0.40 + 0.004);
        Assert.Equal(0.3f, (float)echo, 5); // custom operators get the effective rate
    }

    [Fact]
    public void Effective_rate_is_capped_at_one()
    {
        var storage = PopulationStorage.For<FactorGenome>(1);
        var g = storage.View<FactorGenome>(0);
        g.Real = 0; g.Int = 500; g.Colour = Colour.Red; g.BitsLow = 0; g.BitsHigh = 0;
        var rng = new Rng(22);
        FactorGenome.Mutate(g, 0.5f, ref rng); // Int x4, BitsHigh x4, Colour x2 and Echo x3 are capped at 1
        Assert.NotEqual(500, g.Int);
        Assert.NotEqual(Colour.Red, g.Colour);
        Assert.Equal(65535, g.BitsHigh);       // every bit flipped
        Assert.Equal(1f, g.Echo);
    }

    [Fact]
    public void Factor_zero_never_mutates_but_crossover_still_applies()
    {
        var storage = PopulationStorage.For<FrozenGenome>(3);
        var g = storage.View<FrozenGenome>(0);
        g.Real = 0.25f; g.Many.Fill(0.5f); g.Int = 7; g.Colour = Colour.Blue; g.Frozen = 1234; g.Echo = 0.75f;
        for (int t = 0; t < 500; t++)
        {
            var rng = new Rng(23, 0, (ulong)t);
            FrozenGenome.Mutate(g, 1f, ref rng);
            FrozenGenome.Mutate(g, new GeometricSkip(1f), ref rng);
        }
        Assert.Equal(0.25f, g.Real);
        Assert.All(g.Many.ToArray(), v => Assert.Equal(0.5f, v));
        Assert.Equal(7, g.Int);
        Assert.Equal(Colour.Blue, g.Colour);
        Assert.Equal(1234, g.Frozen);
        Assert.Equal(0.75f, g.Echo); // the custom operator is not called at all
        // The unscaled neighbour keeps flipping; it did not merge with the frozen gene.
        var probe = storage.View<FrozenGenome>(1);
        probe.Free = 0;
        var r = new Rng(25);
        FrozenGenome.Mutate(probe, 1f, ref r);
        Assert.Equal(65535, probe.Free);

        var b = storage.View<FrozenGenome>(1); var c = storage.View<FrozenGenome>(2);
        b.Real = -0.25f; b.Int = 99;
        var seen = new HashSet<float>();
        for (int t = 0; t < 100; t++)
        {
            var rng = new Rng(24, 0, (ulong)t);
            FrozenGenome.Crossover(g, b, c, ref rng);
            seen.Add(c.Real);
        }
        Assert.Equal(2, seen.Count);
    }

    [Fact]
    public void Rate_and_skip_overloads_agree()
    {
        var storage = PopulationStorage.For<SkipFactorGenome>(2);
        foreach (float rate in new[] { 0.02f, 0.1f, 0.5f, 0.9f })
            for (int t = 0; t < 200; t++)
            {
                var x = storage.View<SkipFactorGenome>(0); var y = storage.View<SkipFactorGenome>(1);
                var rx = new Rng(31, 0, (ulong)t); var ry = new Rng(31, 0, (ulong)t);
                SkipFactorGenome.Randomize(x, ref rx);
                SkipFactorGenome.Randomize(y, ref ry);
                var r1 = new Rng(32, 0, (ulong)t); var r2 = new Rng(32, 0, (ulong)t);
                SkipFactorGenome.Mutate(x, rate, ref r1);
                SkipFactorGenome.Mutate(y, new GeometricSkip(rate), ref r2);
                Assert.Equal(x.ToString(), y.ToString());
                Assert.Equal(r1.NextUInt64(), r2.NextUInt64()); // same number of draws
            }
    }

    [Fact]
    public void Scaled_skip_gene_hits_its_scaled_rate()
    {
        const int n = 3000;
        var storage = PopulationStorage.For<SkipFactorGenome>(1);
        long big = 0, plain = 0;
        for (int t = 0; t < n; t++)
        {
            var g = storage.View<SkipFactorGenome>(0);
            g.Big.Clear(); g.Plain.Clear();
            var rng = new Rng(33, 0, (ulong)t);
            SkipFactorGenome.Mutate(g, 0.1f, ref rng);
            foreach (var v in g.Big) if (v != 0) big++;
            foreach (var v in g.Plain) if (v != 0) plain++;
        }
        Assert.InRange(big / (20.0 * n), 0.3 - 0.015, 0.3 + 0.015);
        Assert.InRange(plain / (20.0 * n), 0.1 - 0.01, 0.1 + 0.01);
    }
}
