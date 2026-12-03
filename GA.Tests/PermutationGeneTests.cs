namespace GA.Tests;

// One genome per crossover/mutation pair; the sizes cover n = 1, 2, 3, a small one, one above the stackalloc
// threshold (256) and one far above it.
[Genome]
public readonly ref partial struct PermOx
{
    [Permutation, Gene(Length = 1), OrderCrossover, InversionMutation] public partial Span<int> P1 { get; }
    [Permutation, Gene(Length = 2), OrderCrossover, InversionMutation] public partial Span<int> P2 { get; }
    [Permutation, Gene(Length = 3), OrderCrossover, InversionMutation] public partial Span<int> P3 { get; }
    [Permutation, Gene(Length = 10)] public partial Span<int> P10 { get; } // defaults: OX1 and inversion
    [Permutation, Gene(Length = 300), OrderCrossover, InversionMutation] public partial Span<int> P300 { get; }
    [Permutation, Gene(Length = 1000), OrderCrossover, InversionMutation] public partial Span<int> P1000 { get; }
}

[Genome]
public readonly ref partial struct PermPmx
{
    [Permutation, Gene(Length = 1), PartiallyMappedCrossover, SwapMutation] public partial Span<int> P1 { get; }
    [Permutation, Gene(Length = 2), PartiallyMappedCrossover, SwapMutation] public partial Span<int> P2 { get; }
    [Permutation, Gene(Length = 3), PartiallyMappedCrossover, SwapMutation] public partial Span<int> P3 { get; }
    [Permutation, Gene(Length = 10), PartiallyMappedCrossover, SwapMutation] public partial Span<int> P10 { get; }
    [Permutation, Gene(Length = 300), PartiallyMappedCrossover, SwapMutation] public partial Span<int> P300 { get; }
    [Permutation, Gene(Length = 1000), PartiallyMappedCrossover, SwapMutation] public partial Span<int> P1000 { get; }
}

[Genome]
public readonly ref partial struct PermCx
{
    [Permutation, Gene(Length = 1), CycleCrossover, InsertionMutation] public partial Span<int> P1 { get; }
    [Permutation, Gene(Length = 2), CycleCrossover, InsertionMutation] public partial Span<int> P2 { get; }
    [Permutation, Gene(Length = 3), CycleCrossover, InsertionMutation] public partial Span<int> P3 { get; }
    [Permutation, Gene(Length = 10), CycleCrossover, InsertionMutation] public partial Span<int> P10 { get; }
    [Permutation, Gene(Length = 300), CycleCrossover, InsertionMutation] public partial Span<int> P300 { get; }
    [Permutation, Gene(Length = 1000), CycleCrossover, InsertionMutation] public partial Span<int> P1000 { get; }
}

[Genome]
public readonly ref partial struct PermScramble
{
    [Permutation, Gene(Length = 1), ScrambleMutation] public partial Span<int> P1 { get; }
    [Permutation, Gene(Length = 2), ScrambleMutation] public partial Span<int> P2 { get; }
    [Permutation, Gene(Length = 3), ScrambleMutation] public partial Span<int> P3 { get; }
    [Permutation, Gene(Length = 10), ScrambleMutation] public partial Span<int> P10 { get; }
    [Permutation, Gene(Length = 300), ScrambleMutation] public partial Span<int> P300 { get; }
    [Permutation, Gene(Length = 1000), ScrambleMutation] public partial Span<int> P1000 { get; }
}

[Genome]
public readonly ref partial struct PermRates
{
    [Permutation, Gene(Length = 10, MutationRateFactor = 0.5), SwapMutation] public partial Span<int> Half { get; }
    [Permutation, Gene(Length = 10), SwapMutation] public partial Span<int> Plain { get; }
    [Permutation, Gene(Length = 10, MutationRateFactor = 4), SwapMutation] public partial Span<int> Quad { get; }
    [Permutation, Gene(Length = 10, MutationRateFactor = 0), SwapMutation] public partial Span<int> Frozen { get; }
    [Gene(Length = 10, MutationRateFactor = 0.5), Domain(0, 100), SwapMutation] public partial Span<int> HalfSeq { get; }
}

/// <summary>Item 16: sequence mutations on ordinary Span genes.</summary>
[Genome]
public readonly ref partial struct SeqGenome
{
    [Gene(Length = 12), Domain(-100, 100), InversionMutation] public partial Span<Pt> Inv { get; }
    [Gene(Length = 12), Domain(-100, 100), SwapMutation] public partial Span<Pt> Swap { get; }
    [Gene(Length = 12), Domain(0, 50), InsertionMutation] public partial Span<int> Ins { get; }
    [Gene(Length = 12), Domain(-1, 1), ScrambleMutation] public partial Span<double> Scr { get; }
    [Gene(Length = 12), Domain(-1, 1), InversionMutation] public partial Span<float> Floats { get; }
    [Gene(Length = 12), Domain(-100, 100), SwapMutation] public partial Span<IPair> Pairs { get; }
}

[Genome]
public readonly ref partial struct HeuristicGenome
{
    [Permutation, Gene(Length = 10)] public partial Span<int> Order { get; }                           // D 10, U 1
    [Gene, Domain(-1, 1)] public partial ref float Single { get; }                                   // D 1,  U 1
    [Gene(Length = 5), Domain(-1, 1)] public partial Span<float> Plain { get; }                      // D 5,  U 5
    [Gene(Length = 3), Domain(-1, 1), InversionMutation] public partial Span<Pt> Points { get; }    // D 6,  U 1
    [Gene(Length = 4), Domain(0, 9), ScrambleMutation] public partial Span<int> Ints { get; }        // D 4,  U 1
}

/// <summary>Only permutation genes: small ones on the stack, one rented from the pool, every crossover.</summary>
[Genome]
public readonly ref partial struct PermEngine
{
    [Permutation, Gene(Length = 12)] public partial Span<int> Ox { get; }
    [Permutation, Gene(Length = 300), PartiallyMappedCrossover, SwapMutation] public partial Span<int> Pmx { get; }
    [Permutation, Gene(Length = 40), CycleCrossover, InsertionMutation] public partial Span<int> Cx { get; }
    [Gene(Length = 8), Domain(-1, 1), ScrambleMutation] public partial Span<float> Seq { get; }

    /// <summary>Wants every gene sorted: identity permutations and a ramp.</summary>
    [Fitness(Goal.Minimize)]
    public readonly double Cost()
    {
        double cost = 0;
        for (int i = 0; i < Ox.Length; i++) cost += Math.Abs(Ox[i] - i);
        for (int i = 0; i < Pmx.Length; i++) cost += Math.Abs(Pmx[i] - i);
        for (int i = 0; i < Cx.Length; i++) cost += Math.Abs(Cx[i] - i);
        for (int i = 0; i < Seq.Length; i++) cost += Math.Abs(Seq[i] - (i / 4.0 - 1));
        return cost;
    }
}

public class PermutationGeneTests
{
    private static bool IsPermutation(ReadOnlySpan<int> genes)
    {
        var seen = new bool[genes.Length];
        foreach (int v in genes)
        {
            if ((uint)v >= (uint)genes.Length || seen[v]) return false;
            seen[v] = true;
        }
        return true;
    }

    private static int[] Range(int n) => Enumerable.Range(0, n).ToArray();
    private static int[] Shuffled(int n, ref Rng rng) { var a = new int[n]; PermutationOperators.Randomize(a, ref rng); return a; }
    private static int[] OneBased(params int[] values) => values.Select(v => v - 1).ToArray();

    private static int[][] Genes(PermOx g) => [g.P1.ToArray(), g.P2.ToArray(), g.P3.ToArray(), g.P10.ToArray(), g.P300.ToArray(), g.P1000.ToArray()];
    private static int[][] Genes(PermPmx g) => [g.P1.ToArray(), g.P2.ToArray(), g.P3.ToArray(), g.P10.ToArray(), g.P300.ToArray(), g.P1000.ToArray()];
    private static int[][] Genes(PermCx g) => [g.P1.ToArray(), g.P2.ToArray(), g.P3.ToArray(), g.P10.ToArray(), g.P300.ToArray(), g.P1000.ToArray()];
    private static int[][] Genes(PermScramble g) => [g.P1.ToArray(), g.P2.ToArray(), g.P3.ToArray(), g.P10.ToArray(), g.P300.ToArray(), g.P1000.ToArray()];

    private static readonly int[] Sizes = [1, 2, 3, 10, 300, 1000];

    private static void AssertAllPermutations(int[][] genes)
    {
        Assert.Equal(Sizes.Length, genes.Length);
        for (int i = 0; i < genes.Length; i++)
        {
            Assert.Equal(Sizes[i], genes[i].Length);
            Assert.True(IsPermutation(genes[i]), $"gene of size {Sizes[i]} is not a permutation");
        }
    }

    // ---- validity over many trials, every operator, every size -------------------------------------------

    [Fact]
    public void Ox_and_inversion_keep_permutations()
    {
        var storage = PopulationStorage.For<PermOx>(3);
        for (int t = 0; t < 40; t++)
        {
            var rng = new Rng(1, 0, (ulong)t);
            PermOx a = storage.View<PermOx>(0), b = storage.View<PermOx>(1), c = storage.View<PermOx>(2);
            PermOx.Randomize(a, ref rng); PermOx.Randomize(b, ref rng);
            AssertAllPermutations(Genes(a));
            PermOx.Crossover(a, b, c, ref rng); AssertAllPermutations(Genes(c));
            PermOx.Mutate(c, 1f, ref rng); AssertAllPermutations(Genes(c));
            PermOx.Crossover(a, b, a, ref rng); AssertAllPermutations(Genes(a)); // child aliases a parent
            PermOx.Mutate(a, 1f, ref rng); AssertAllPermutations(Genes(a));
        }
    }

    [Fact]
    public void Pmx_and_swap_keep_permutations()
    {
        var storage = PopulationStorage.For<PermPmx>(3);
        for (int t = 0; t < 40; t++)
        {
            var rng = new Rng(2, 0, (ulong)t);
            PermPmx a = storage.View<PermPmx>(0), b = storage.View<PermPmx>(1), c = storage.View<PermPmx>(2);
            PermPmx.Randomize(a, ref rng); PermPmx.Randomize(b, ref rng);
            PermPmx.Crossover(a, b, c, ref rng); AssertAllPermutations(Genes(c));
            PermPmx.Mutate(c, 1f, ref rng); AssertAllPermutations(Genes(c));
            PermPmx.Crossover(a, b, b, ref rng); AssertAllPermutations(Genes(b));
        }
    }

    [Fact]
    public void Cx_and_insertion_keep_permutations()
    {
        var storage = PopulationStorage.For<PermCx>(3);
        for (int t = 0; t < 40; t++)
        {
            var rng = new Rng(3, 0, (ulong)t);
            PermCx a = storage.View<PermCx>(0), b = storage.View<PermCx>(1), c = storage.View<PermCx>(2);
            PermCx.Randomize(a, ref rng); PermCx.Randomize(b, ref rng);
            PermCx.Crossover(a, b, c, ref rng); AssertAllPermutations(Genes(c));
            PermCx.Mutate(c, 1f, ref rng); AssertAllPermutations(Genes(c));
            PermCx.Crossover(a, b, a, ref rng); AssertAllPermutations(Genes(a));
        }
    }

    [Fact]
    public void Scramble_and_the_default_crossover_keep_permutations()
    {
        var storage = PopulationStorage.For<PermScramble>(3);
        for (int t = 0; t < 40; t++)
        {
            var rng = new Rng(4, 0, (ulong)t);
            PermScramble a = storage.View<PermScramble>(0), b = storage.View<PermScramble>(1), c = storage.View<PermScramble>(2);
            PermScramble.Randomize(a, ref rng); PermScramble.Randomize(b, ref rng);
            PermScramble.Crossover(a, b, c, ref rng); AssertAllPermutations(Genes(c));
            PermScramble.Mutate(c, 1f, ref rng); AssertAllPermutations(Genes(c));
        }
    }

    [Fact]
    public void Randomize_is_a_uniform_shuffle()
    {
        // 3! = 6 permutations, each expected 1/6 of the time.
        var counts = new Dictionary<string, int>();
        for (int t = 0; t < 6000; t++)
        {
            var rng = new Rng(5, 0, (ulong)t);
            var p = new int[3];
            PermutationOperators.Randomize(p, ref rng);
            string key = string.Join(",", p);
            counts[key] = counts.GetValueOrDefault(key) + 1;
        }
        Assert.Equal(6, counts.Count);
        Assert.All(counts.Values, c => Assert.InRange(c, 850, 1150));
    }

    [Fact]
    public void Operators_work_on_every_size_directly()
    {
        foreach (int n in new[] { 1, 2, 3, 10, 255, 256, 257, 300, 1000 })
            for (int t = 0; t < 10; t++)
            {
                var rng = new Rng(6, (ulong)n, (ulong)t);
                var a = Shuffled(n, ref rng); var b = Shuffled(n, ref rng); var c = new int[n];
                PermutationOperators.OrderCrossover(a, b, c, ref rng); Assert.True(IsPermutation(c));
                PermutationOperators.PartiallyMappedCrossover(a, b, c, ref rng); Assert.True(IsPermutation(c));
                PermutationOperators.CycleCrossover(a, b, c, ref rng); Assert.True(IsPermutation(c));
                PermutationOperators.PositionBasedCrossover(a, b, c, ref rng); Assert.True(IsPermutation(c));
                PermutationOperators.AlternatingPositionCrossover(a, b, c, ref rng); Assert.True(IsPermutation(c));
                PermutationOperators.EdgeRecombinationCrossover(a, b, c, ref rng); Assert.True(IsPermutation(c));
                SequenceOperators.Displacement<int>(c, 1f, ref rng); Assert.True(IsPermutation(c));
                SequenceOperators.Inversion<int>(c, 1f, ref rng); Assert.True(IsPermutation(c));
                SequenceOperators.Swap<int>(c, 1f, ref rng); Assert.True(IsPermutation(c));
                SequenceOperators.Insertion<int>(c, 1f, ref rng); Assert.True(IsPermutation(c));
                SequenceOperators.Scramble<int>(c, 1f, ref rng); Assert.True(IsPermutation(c));
            }
    }

    // ---- textbook examples with fixed cuts ---------------------------------------------------------------

    [Fact]
    public void Order_crossover_matches_the_textbook_example()
    {
        var a = OneBased(1, 2, 3, 4, 5, 6, 7, 8, 9);
        var b = OneBased(4, 5, 2, 1, 8, 7, 6, 9, 3);
        var child = new int[9];
        PermutationOperators.OrderCrossover(a, b, child, 3, 7); // section 4 5 6 7 of A
        Assert.Equal(OneBased(2, 1, 8, 4, 5, 6, 7, 9, 3), child);
    }

    [Fact]
    public void Pmx_matches_the_textbook_example()
    {
        var a = OneBased(1, 2, 3, 4, 5, 6, 7, 8, 9);
        var b = OneBased(9, 3, 7, 8, 2, 6, 5, 1, 4);
        var child = new int[9];
        PermutationOperators.PartiallyMappedCrossover(a, b, child, 3, 7); // section 4 5 6 7 of A, mapped 4-8 5-2 6-6 7-5
        Assert.Equal(OneBased(9, 3, 2, 4, 5, 6, 7, 1, 8), child);
    }

    [Fact]
    public void Cycle_crossover_matches_the_textbook_example()
    {
        var a = OneBased(1, 2, 3, 4, 5, 6, 7, 8, 9);
        var b = OneBased(9, 3, 7, 8, 2, 6, 5, 1, 4);
        var child = new int[9];
        // Cycles of positions: {0, 8, 3, 7}, {1, 2, 6, 4}, {5}. Taken alternately, the first from A.
        PermutationOperators.CycleCrossover(a, b, child, startWithA: true);
        Assert.Equal(OneBased(1, 3, 7, 4, 2, 6, 5, 8, 9), child);
        PermutationOperators.CycleCrossover(a, b, child, startWithA: false);
        Assert.Equal(OneBased(9, 2, 3, 8, 5, 6, 7, 1, 4), child);
    }

    [Fact]
    public void Extreme_cuts_return_one_parent()
    {
        var a = OneBased(3, 1, 4, 2, 5);
        var b = OneBased(5, 4, 3, 2, 1);
        var child = new int[5];
        foreach (int cut in new[] { 0, 2, 5 })
        {
            PermutationOperators.OrderCrossover(a, b, child, cut, cut); Assert.Equal(b, child); // empty section: B's order
            PermutationOperators.PartiallyMappedCrossover(a, b, child, cut, cut); Assert.Equal(b, child);
        }
        PermutationOperators.OrderCrossover(a, b, child, 0, 5); Assert.Equal(a, child);        // whole section: A
        PermutationOperators.PartiallyMappedCrossover(a, b, child, 0, 5); Assert.Equal(a, child);
        PermutationOperators.CycleCrossover(a, a, child, startWithA: true); Assert.Equal(a, child);
        // One single cycle takes everything from the starting parent.
        var rotated = OneBased(2, 3, 4, 5, 1);
        var identity = OneBased(1, 2, 3, 4, 5);
        PermutationOperators.CycleCrossover(identity, rotated, child, startWithA: false); Assert.Equal(rotated, child);
    }

    [Fact]
    public void Crossovers_are_alias_safe()
    {
        var a = OneBased(1, 2, 3, 4, 5, 6, 7, 8, 9);
        var b = OneBased(9, 3, 7, 8, 2, 6, 5, 1, 4);

        var x = (int[])a.Clone(); PermutationOperators.OrderCrossover(x, b, x, 3, 7);
        var expected = new int[9]; PermutationOperators.OrderCrossover(a, b, expected, 3, 7);
        Assert.Equal(expected, x);

        x = (int[])b.Clone(); PermutationOperators.OrderCrossover(a, x, x, 3, 7);
        Assert.Equal(expected, x);

        PermutationOperators.PartiallyMappedCrossover(a, b, expected, 3, 7);
        x = (int[])a.Clone(); PermutationOperators.PartiallyMappedCrossover(x, b, x, 3, 7); Assert.Equal(expected, x);
        x = (int[])b.Clone(); PermutationOperators.PartiallyMappedCrossover(a, x, x, 3, 7); Assert.Equal(expected, x);

        PermutationOperators.CycleCrossover(a, b, expected, startWithA: true);
        x = (int[])a.Clone(); PermutationOperators.CycleCrossover(x, b, x, startWithA: true); Assert.Equal(expected, x);
        x = (int[])b.Clone(); PermutationOperators.CycleCrossover(a, x, x, startWithA: true); Assert.Equal(expected, x);
    }

    // ---- children inherit from both parents --------------------------------------------------------------

    [Fact]
    public void Children_inherit_from_both_parents()
    {
        const int n = 12;
        int differentFromBoth = 0, cxMixed = 0;
        for (int t = 0; t < 200; t++)
        {
            var rng = new Rng(7, 0, (ulong)t);
            var a = Range(n);
            var b = Shuffled(n, ref rng);
            var ox = new int[n]; var pmx = new int[n]; var cx = new int[n];
            PermutationOperators.OrderCrossover(a, b, ox, ref rng);
            PermutationOperators.PartiallyMappedCrossover(a, b, pmx, ref rng);
            PermutationOperators.CycleCrossover(a, b, cx, ref rng);

            Assert.True(Enumerable.Range(0, n + 1).SelectMany(p => Enumerable.Range(p, n + 1 - p).Select(q => (p, q)))
                .Any(cut => IsOx(a, b, ox, cut.p, cut.q)), "OX1 child does not match any cut");
            Assert.True(Enumerable.Range(0, n + 1).SelectMany(p => Enumerable.Range(p, n + 1 - p).Select(q => (p, q)))
                .Any(cut => IsPmx(a, b, pmx, cut.p, cut.q)), "PMX child does not match any cut");
            for (int i = 0; i < n; i++) Assert.True(cx[i] == a[i] || cx[i] == b[i]); // CX: each position from a parent

            if (!ox.SequenceEqual(a) && !ox.SequenceEqual(b) && !pmx.SequenceEqual(a) && !pmx.SequenceEqual(b)) differentFromBoth++;
            if (!cx.SequenceEqual(a) && !cx.SequenceEqual(b)) cxMixed++; // takes cycles of both parents
        }
        Assert.True(differentFromBoth > 100, $"{differentFromBoth}");
        Assert.True(cxMixed > 20, $"{cxMixed}");
    }

    private static bool IsOx(int[] a, int[] b, int[] child, int p, int q)
    {
        int n = a.Length;
        for (int i = p; i < q; i++) if (child[i] != a[i]) return false;
        var inSection = new HashSet<int>(a[p..q]);
        var rest = new List<int>();
        for (int k = 0; k < n; k++) { int v = b[(q + k) % n]; if (!inSection.Contains(v)) rest.Add(v); }
        for (int k = 0; k < rest.Count; k++) if (child[(q + k) % n] != rest[k]) return false;
        return true;
    }

    private static bool IsPmx(int[] a, int[] b, int[] child, int p, int q)
    {
        int n = a.Length;
        for (int i = p; i < q; i++) if (child[i] != a[i]) return false;
        var inSection = new HashSet<int>(a[p..q]);
        for (int j = 0; j < n; j++)
            if ((j < p || j >= q) && !inSection.Contains(b[j]) && child[j] != b[j]) return false; // no clash: B's value stays
        return IsPermutation(child);
    }

    // ---- mutations really change the permutation ----------------------------------------------------------

    [Fact]
    public void Swap_inversion_and_insertion_always_change_a_permutation()
    {
        foreach (int n in new[] { 2, 3, 10, 300 })
            for (int t = 0; t < 300; t++)
            {
                var rng = new Rng(8, (ulong)n, (ulong)t);
                var original = Shuffled(n, ref rng);
                var p = (int[])original.Clone();
                SequenceOperators.Swap<int>(p, 1f, ref rng);
                Assert.Equal(2, p.Where((v, i) => v != original[i]).Count()); // exactly two positions
                Assert.True(IsPermutation(p));

                p = (int[])original.Clone();
                SequenceOperators.Inversion<int>(p, 1f, ref rng);
                Assert.NotEqual(original, p);
                int lo = Enumerable.Range(0, n).First(i => p[i] != original[i]);
                int hi = Enumerable.Range(0, n).Last(i => p[i] != original[i]);
                for (int i = lo; i <= hi; i++) Assert.Equal(original[lo + hi - i], p[i]); // a reversed segment

                p = (int[])original.Clone();
                SequenceOperators.Insertion<int>(p, 1f, ref rng);
                Assert.NotEqual(original, p);
                Assert.True(IsPermutation(p));
                // One item left its place; with it removed, the rest keep their relative order.
                bool moved = Enumerable.Range(0, n).Any(item =>
                    original.Where(v => v != original[item]).SequenceEqual(p.Where(v => v != original[item])));
                Assert.True(moved);
            }
    }

    [Fact]
    public void With_two_items_every_mutation_but_scramble_swaps_them()
    {
        for (int t = 0; t < 100; t++)
        {
            var rng = new Rng(9, 0, (ulong)t);
            foreach (var mutate in new Action<int[], Rng>[]
                { (p, r) => SequenceOperators.Swap<int>(p, 1f, ref r), (p, r) => SequenceOperators.Inversion<int>(p, 1f, ref r), (p, r) => SequenceOperators.Insertion<int>(p, 1f, ref r) })
            {
                var p = new[] { 0, 1 };
                mutate(p, rng);
                Assert.Equal(new[] { 1, 0 }, p);
            }
        }
    }

    [Fact]
    public void Scramble_usually_changes_the_permutation()
    {
        int changed = 0;
        for (int t = 0; t < 1000; t++)
        {
            var rng = new Rng(10, 0, (ulong)t);
            var p = Range(10);
            SequenceOperators.Scramble<int>(p, 1f, ref rng);
            Assert.True(IsPermutation(p));
            if (!p.SequenceEqual(Range(10))) changed++;
        }
        Assert.InRange(changed, 750, 1000); // about 86%: a two-item segment is unchanged half of the time
    }

    [Fact]
    public void One_item_is_left_alone()
    {
        var rng = new Rng(11);
        foreach (var mutate in new Action<int[], Rng>[]
            { (p, r) => SequenceOperators.Swap<int>(p, 1f, ref r), (p, r) => SequenceOperators.Inversion<int>(p, 1f, ref r),
              (p, r) => SequenceOperators.Insertion<int>(p, 1f, ref r), (p, r) => SequenceOperators.Scramble<int>(p, 1f, ref r) })
        {
            var p = new[] { 0 };
            mutate(p, rng);
            Assert.Equal(new[] { 0 }, p);
        }
        var one = new int[1]; var other = new int[1];
        PermutationOperators.OrderCrossover(one, other, one, ref rng);
        PermutationOperators.PartiallyMappedCrossover(one, other, one, ref rng);
        PermutationOperators.CycleCrossover(one, other, one, ref rng);
        Assert.Equal(new[] { 0 }, one);
    }

    // ---- mutation rate and factor ------------------------------------------------------------------------

    [Fact]
    public void Mutation_frequency_follows_the_rate_and_the_factor()
    {
        const int trials = 20000;
        const float rate = 0.2f;
        var storage = PopulationStorage.For<PermRates>(1);
        int half = 0, plain = 0, quad = 0, frozen = 0, halfSeq = 0;
        for (int t = 0; t < trials; t++)
        {
            var g = storage.View<PermRates>(0);
            for (int i = 0; i < 10; i++) { g.Half[i] = i; g.Plain[i] = i; g.Quad[i] = i; g.Frozen[i] = i; g.HalfSeq[i] = i; }
            var rng = new Rng(12, 0, (ulong)t);
            PermRates.Mutate(g, rate, ref rng);
            if (!g.Half.SequenceEqual(Range(10))) half++;
            if (!g.Plain.SequenceEqual(Range(10))) plain++;
            if (!g.Quad.SequenceEqual(Range(10))) quad++;
            if (!g.Frozen.SequenceEqual(Range(10))) frozen++;
            if (!g.HalfSeq.SequenceEqual(Range(10))) halfSeq++;
        }
        // A swap on distinct items always changes them, so the share of changed genes is the effective rate.
        Assert.InRange(half / (double)trials, 0.10 - 0.02, 0.10 + 0.02);
        Assert.InRange(plain / (double)trials, 0.20 - 0.02, 0.20 + 0.02);
        Assert.InRange(quad / (double)trials, 0.80 - 0.02, 0.80 + 0.02);   // min(1, 0.2 * 4)
        Assert.Equal(0, frozen);
        Assert.InRange(halfSeq / (double)trials, 0.10 - 0.02, 0.10 + 0.02);
    }

    [Fact]
    public void Rates_zero_and_one_mutate_never_and_always()
    {
        var storage = PopulationStorage.For<PermRates>(1);
        var g = storage.View<PermRates>(0);
        for (int t = 0; t < 200; t++)
        {
            for (int i = 0; i < 10; i++) { g.Half[i] = i; g.Plain[i] = i; g.Quad[i] = i; g.Frozen[i] = i; g.HalfSeq[i] = i; }
            var rng = new Rng(13, 0, (ulong)t);
            PermRates.Mutate(g, 0f, ref rng);
            Assert.True(g.Half.SequenceEqual(Range(10)) && g.Plain.SequenceEqual(Range(10)) && g.Quad.SequenceEqual(Range(10)));
            PermRates.Mutate(g, 1f, ref rng);
            Assert.False(g.Plain.SequenceEqual(Range(10)));
            Assert.False(g.Quad.SequenceEqual(Range(10)));
            Assert.True(g.Frozen.SequenceEqual(Range(10)));
        }
    }

    // ---- corrupt parents ---------------------------------------------------------------------------------

    [Fact]
    public void Corrupt_parents_throw_or_finish_but_never_write_out_of_bounds_or_hang()
    {
        var rng = new Rng(14);
        int threw = 0;
        for (int t = 0; t < 3000; t++)
        {
            int n = 1 + rng.NextInt(12);
            var a = new int[n]; var b = new int[n];
            for (int i = 0; i < n; i++) { a[i] = rng.NextInt(n + 4) - 2; b[i] = rng.NextInt(n + 4) - 2; } // duplicates and out-of-range values
            if (t % 3 == 0) a = Shuffled(n, ref rng);                                                  // only one corrupt parent
            else if (t % 3 == 1) b = Shuffled(n, ref rng);

            for (int op = 0; op < 6; op++)
            {
                // A sentinel after the child catches writes past its end (the guard bytes of the array are not visible).
                var buffer = new int[n + 1]; buffer[n] = int.MinValue;
                Array.Fill(buffer, 12345, 0, n);
                try
                {
                    var child = buffer.AsSpan(0, n);
                    switch (op)
                    {
                        case 0: PermutationOperators.OrderCrossover(a, b, child, ref rng); break;
                        case 1: PermutationOperators.PartiallyMappedCrossover(a, b, child, ref rng); break;
                        case 2: PermutationOperators.CycleCrossover(a, b, child, ref rng); break;
                        case 3: PermutationOperators.PositionBasedCrossover(a, b, child, ref rng); break;
                        case 4: PermutationOperators.AlternatingPositionCrossover(a, b, child, ref rng); break;
                        default: PermutationOperators.EdgeRecombinationCrossover(a, b, child, ref rng); break;
                    }
                }
                catch (Exception e) when (e is IndexOutOfRangeException or InvalidOperationException)
                {
                    threw++;
                    Assert.All(buffer.Take(n), v => Assert.Equal(12345, v)); // nothing written before the failure
                }
                Assert.Equal(int.MinValue, buffer[n]);
            }
        }
        Assert.True(threw > 1000, $"{threw}"); // the corrupt input is detected, not silently accepted
    }

    // ---- item 16: sequence mutations on ordinary Span genes ------------------------------------------------

    [Fact]
    public void Sequence_mutations_keep_struct_items_whole_and_preserve_the_multiset()
    {
        var storage = PopulationStorage.For<SeqGenome>(1);
        int scrambleChanged = 0;
        for (int t = 0; t < 400; t++)
        {
            var g = storage.View<SeqGenome>(0);
            for (int i = 0; i < 12; i++)
            {
                g.Inv[i] = new Pt(i + 1, i + 1);
                g.Swap[i] = new Pt(i + 1, i + 1);
                g.Ins[i] = i + 1;
                g.Scr[i] = (i + 1) / 100.0;
                g.Floats[i] = (i + 1) / 100f;
                g.Pairs[i] = new IPair(i + 1, i + 1);
            }
            var rng = new Rng(15, 0, (ulong)t);
            SeqGenome.Mutate(g, 1f, ref rng); // the genome's only mutations are the sequence ones: rate 1 applies each once

            Assert.All(g.Inv.ToArray(), p => Assert.Equal(p.X, p.Y));
            Assert.All(g.Swap.ToArray(), p => Assert.Equal(p.X, p.Y));
            Assert.All(g.Pairs.ToArray(), p => Assert.Equal(p.A, p.B));
            Assert.Equal(Enumerable.Range(1, 12).Select(i => (float)i), g.Inv.ToArray().Select(p => p.X).Order());
            Assert.Equal(Enumerable.Range(1, 12).Select(i => (float)i), g.Swap.ToArray().Select(p => p.X).Order());
            Assert.Equal(Enumerable.Range(1, 12), g.Ins.ToArray().Order());
            Assert.Equal(Enumerable.Range(1, 12).Select(i => i / 100.0), g.Scr.ToArray().Order());
            Assert.Equal(Enumerable.Range(1, 12).Select(i => i / 100f), g.Floats.ToArray().Order());
            Assert.Equal(Enumerable.Range(1, 12), g.Pairs.ToArray().Select(p => p.A).Order());

            Assert.NotEqual(Enumerable.Range(1, 12).Select(i => (float)i), g.Inv.ToArray().Select(p => p.X));
            Assert.NotEqual(Enumerable.Range(1, 12).Select(i => (float)i), g.Swap.ToArray().Select(p => p.X));
            Assert.NotEqual(Enumerable.Range(1, 12), g.Ins.ToArray());
            Assert.NotEqual(Enumerable.Range(1, 12).Select(i => i / 100f), g.Floats.ToArray());
            if (!g.Scr.ToArray().SequenceEqual(Enumerable.Range(1, 12).Select(i => i / 100.0))) scrambleChanged++;
        }
        Assert.True(scrambleChanged > 300, $"{scrambleChanged}");
    }

    [Fact]
    public void Sequence_mutation_genes_are_one_mutable_unit_each()
    {
        Assert.Equal(6, SeqGenome.GeneCount); // 72 scalars, but six genes mutated as a whole
    }

    [Fact]
    public void Sequence_mutations_do_not_create_new_values()
    {
        // Values only come from initialisation and crossover; a pure mutation run keeps the set of values.
        var storage = PopulationStorage.For<SeqGenome>(1);
        var g = storage.View<SeqGenome>(0);
        var rng = new Rng(16);
        SeqGenome.Randomize(g, ref rng);
        var before = g.Floats.ToArray().Order().ToArray();
        for (int t = 0; t < 100; t++) SeqGenome.Mutate(g, 1f, ref rng);
        Assert.Equal(before, g.Floats.ToArray().Order());
    }

    // ---- the engine --------------------------------------------------------------------------------------

    [Fact]
    public void Heuristic_counts_n_variables_and_one_unit_per_permutation_gene()
    {
        // 10 + 1 + 5 + 6 + 4 variables; 1 + 1 + 5 + 1 + 1 units.
        Assert.Equal(9, HeuristicGenome.GeneCount);
        var o = HeuristicGenome.RecommendedOptions;
        Assert.Equal(200, o.PopulationSize);          // 10 x D = 260, capped
        Assert.Equal(new FixedRate(1f / 15), o.MutationRate);         // 1 / (U + B): B = 6 BLX scalars (Single, Plain)
        Assert.Equal(1300, o.MaxGenerations);          // 50 x D
        Assert.Equal(104, HeuristicGenome.RecordSize); // 12 floats (48 B) + 14 ints (56 B)


        // Six permutation genes of 1 + 2 + 3 + 10 + 300 + 1000 items: six units, 1316 variables (population capped at 200).
        Assert.Equal(6, PermOx.GeneCount);
        Assert.Equal(200, PermOx.RecommendedOptions.PopulationSize);
        Assert.Equal(new FixedRate(1f / 6), PermOx.RecommendedOptions.MutationRate);

        // 1 / U = 1 is capped at 0.2, also for options that don't set a rate.
        Assert.Equal(1, TestTour.GeneCount);
        Assert.Equal(new FixedRate(0.2f), TestTour.RecommendedOptions.MutationRate);
        Assert.Equal(0.2f, new GeneticAlgorithm<TestTour>(new TestTsp(TestTour.Cities, 1), new GaOptions { PopulationSize = 10 }).MutationRate);
        Assert.Equal(5000, PermOx.RecommendedOptions.MaxGenerations); // 50 x 1316, capped
    }

    [Fact]
    public void Parallel_runs_equal_sequential_runs()
    {
        var serial = GeneticAlgorithm.Create<PermEngine>(o => o with { Seed = 3, PopulationSize = 100, Parallel = false });
        var parallel = GeneticAlgorithm.Create<PermEngine>(o => o with { Seed = 3, PopulationSize = 100, Parallel = true });
        serial.Run(40);
        parallel.Run(40);
        Assert.Equal(serial.Scores.ToArray(), parallel.Scores.ToArray());
        Assert.Equal(serial.Best.ToString(), parallel.Best.ToString());
        for (int i = 0; i < 100; i += 17)
        {
            Assert.Equal(serial[i].ToString(), parallel[i].ToString());
            Assert.True(IsPermutation(serial[i].Ox) && IsPermutation(serial[i].Pmx) && IsPermutation(serial[i].Cx));
        }
    }
}

[Collection("AllocationRegression")]
public class PermutationAllocationTests
{
    [Fact]
    public void Serial_steps_with_permutation_genes_do_not_allocate()
    {
        // Gene sizes 12 and 40 use stack scratch, 300 rents from ArrayPool<int>.Shared (the first rent allocates).
        var ga = GeneticAlgorithm.Create<PermEngine>(o => o with { Seed = 1, PopulationSize = 100, Parallel = false });
        ga.Run(60);

        long before = GC.GetAllocatedBytesForCurrentThread();
        ga.Run(300);
        Assert.Equal(0, (GC.GetAllocatedBytesForCurrentThread() - before) / 300);
    }
}
