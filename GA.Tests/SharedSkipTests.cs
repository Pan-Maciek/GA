namespace GA.Tests;

/// <summary>Short genes of every unit-wise kind: their Mutate walks all 2 + 3 + 1 + 5 + 1 + 4 = 16 units with one skip.</summary>
[Genome]
public readonly ref partial struct SharedSkipGenome
{
    [Gene(Length = 2), Domain(0, 1)] public partial Span<float> F { get; }
    [Gene(Length = 3), Domain(0, 1_000_000), RandomResetMutation] public partial Span<int> I { get; }
    [Gene] public partial Direction D { get; set; }
    [Binary(Bits = 5), Gene, Domain(0, 1)] public partial float B { get; set; }
    [Gene, Domain(-1, 1), GaussianMutation(0.3)] public partial double G { get; set; }
    [Gene(Length = 4)] public partial Span<Direction> E { get; }

    [Fitness(Goal.Maximize)] public double Fit() => 0;
}

public class SharedSkipTests
{
    [Fact]
    public void Every_unit_is_mutated_independently_with_the_rate()
    {
        const int Trials = 40_000, Units = 16;
        const float Rate = 0.1f;
        var before = PopulationStorage.For<SharedSkipGenome>(1);
        var after = PopulationStorage.For<SharedSkipGenome>(1);
        var rng = new Rng(21);
        var changed = new int[Units];
        int firstAndLast = 0;
        var flags = new bool[Units];
        for (int t = 0; t < Trials; t++)
        {
            var g = before.View<SharedSkipGenome>(0);
            SharedSkipGenome.Randomize(g, ref rng);
            before.CopyTo(0, after, 0);
            var m = after.View<SharedSkipGenome>(0);
            SharedSkipGenome.Mutate(m, Rate, ref rng);
            Fill(g, m, flags);
            for (int u = 0; u < Units; u++) if (flags[u]) changed[u]++;
            if (flags[0] && flags[Units - 1]) firstAndLast++;
        }
        // Binomial(40 000, 0.1): sd 60, so ±5 sd is ±300 changes.
        foreach (int c in changed) Assert.InRange(c, Trials * Rate - 300, Trials * Rate + 300);
        // Units of the first and last gene, apart in the walk: their joint chance is rate² (sd 20).
        Assert.InRange(firstAndLast, Trials * Rate * Rate - 100, Trials * Rate * Rate + 100);

        static void Fill(SharedSkipGenome a, SharedSkipGenome b, bool[] flags)
        {
            int k = 0;
            for (int i = 0; i < 2; i++) flags[k++] = a.F[i] != b.F[i];
            for (int i = 0; i < 3; i++) flags[k++] = a.I[i] != b.I[i];
            flags[k++] = a.D != b.D;
            ulong flipped = Code(a.B) ^ Code(b.B);
            for (int i = 0; i < 5; i++) flags[k++] = ((flipped >> i) & 1) != 0;
            flags[k++] = a.G != b.G;
            for (int i = 0; i < 4; i++) flags[k++] = a.E[i] != b.E[i];
        }

        // The stored (Gray) code of B: encoding a decoded value gives back its code exactly.
        static ulong Code(float value)
        {
            var bits = new ulong[1];
            BitCodec.EncodeReal(bits, 0, 5, 0f, 1f, true, value);
            return bits[0];
        }
    }
}
