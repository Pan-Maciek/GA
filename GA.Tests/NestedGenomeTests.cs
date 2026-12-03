using System.Collections.Immutable;
using GA.Generators;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using static GA.Tests.GeneratorTests;

namespace GA.Tests;

public enum Fuel { Petrol, Diesel, Electric }

/// <summary>Every storage type: float, double, int, and bits (binary and enum genes).</summary>
[Genome]
public readonly ref partial struct Engine
{
    [Gene, Domain(0, 1)] public partial ref float Power { get; }
    [Gene(Length = 3), Domain(-5, 5)] public partial Span<double> Cylinders { get; }
    [Gene, Domain(0, 9)] public partial ref int Gear { get; }
    [Binary(Bits = 10), Gene, Domain(0, 1)] public partial float Tune { get; set; }
    [Gene] public partial Fuel Fuel { get; set; }
}

/// <summary>Floats, ints, and a permutation.</summary>
[Genome]
public readonly ref partial struct Wheel
{
    [Gene(Length = 2), Domain(0, 1)] public partial Span<float> Pressure { get; }
    [Gene, Domain(0, 3)] public partial ref int Id { get; }
    [Permutation, Gene(Length = 5)] public partial Span<int> Lugs { get; }
}

[Genome]
public readonly ref partial struct Car
{
    [Gene, Domain(0, 1)] public partial ref float Drag { get; }
    [Gene, Domain(0, 100)] public partial ref int Seats { get; }
    [Gene] public partial Engine Engine { get; }
    [Gene(Length = 4)] public partial GenomeSpan<Wheel> Wheels { get; }
}

/// <summary>Several levels, and nothing but nested genomes.</summary>
[Genome]
public readonly ref partial struct Fleet
{
    [Gene(Length = 3)] public partial GenomeSpan<Car> Cars { get; }
    [Gene] public partial Engine Spare { get; }
}

/// <summary>Ten ints from [1, 1000]; a zeroed record has none of them mutated, and random reset never writes 0.</summary>
[Genome]
public readonly ref partial struct Cells
{
    [Gene(Length = 64), Domain(1, 1000)] public partial Span<int> V { get; }
}

[Genome]
public readonly ref partial struct FactorHolder
{
    [Gene] public partial Cells Plain { get; }
    [Gene(MutationRateFactor = 0.5)] public partial Cells Half { get; }
    [Gene(MutationRateFactor = 0)] public partial Cells Frozen { get; }
    [Gene(MutationRateFactor = 4)] public partial Cells Quad { get; }
    [Gene(Length = 2, MutationRateFactor = 0.5)] public partial GenomeSpan<Cells> HalfMany { get; }
}

[Genome]
public readonly ref partial struct Boosted
{
    [Gene(Length = 4), Domain(0, 1), Mutation<ToMax>, Crossover<TakeB>] public partial Span<float> X { get; }
}

[Genome]
public readonly ref partial struct BoostedHolder
{
    [Gene, Domain(0, 1)] public partial ref float Own { get; }
    [Gene] public partial Boosted One { get; }
    [Gene(Length = 2)] public partial GenomeSpan<Boosted> Many { get; }
    [Gene(MutationRateFactor = 0)] public partial Boosted Frozen { get; }
}

[Genome]
public readonly ref partial struct Mix
{
    [Gene(Length = 16), Domain(0, 100), UniformCrossover] public partial Span<int> V { get; }
}

[Genome]
public readonly ref partial struct MixParent
{
    [Gene] public partial Mix One { get; }
    [Gene(Length = 3)] public partial GenomeSpan<Mix> Many { get; }
}

/// <summary>The sample's problem (GA.Samples/Car.cs) with a fixed seed: every gene has a known target.</summary>
[Genome]
public readonly ref partial struct SampleEngine
{
    [Gene, Domain(50, 400)] public partial ref float Power { get; }
    [Gene, Domain(1, 6)] public partial ref double Displacement { get; }
}

[Genome]
public readonly ref partial struct SampleWheel
{
    [Gene, Domain(1.5, 3.5)] public partial ref float Pressure { get; }
    [Gene, Domain(-5, 5)] public partial ref float Camber { get; }
}

[Genome]
public readonly ref partial struct SampleCar
{
    [Gene, Domain(0.2, 0.5)] public partial ref float Drag { get; }
    [Gene] public partial SampleEngine Engine { get; }
    [Gene(Length = 4, MutationRateFactor = 0.5)] public partial GenomeSpan<SampleWheel> Wheels { get; }
}

[Problem]
public sealed partial class SampleCarProblem
{
    [Fitness(Goal.Minimize)]
    public double Distance(SampleCar car)
    {
        double total = Square(car.Drag, 0.3, 0.2, 0.5) +
                       Square(car.Engine.Power, 250, 50, 400) +
                       Square(car.Engine.Displacement, 2.5, 1, 6);
        for (int i = 0; i < car.Wheels.Length; i++)
        {
            var wheel = car.Wheels[i];
            total += Square(wheel.Pressure, 2.2 + 0.1 * i, 1.5, 3.5) + Square(wheel.Camber, -1.5, -5, 5);
        }
        return total;
    }

    private static double Square(double value, double target, double min, double max)
    {
        double deviation = (value - target) / (max - min);
        return deviation * deviation;
    }
}

/// <summary>Pushes every gene of a <see cref="Car"/> towards the top of its domain, to test the edges.</summary>
[Problem]
public sealed partial class CarEdges
{
    [Fitness]
    public double Sum(Car car)
    {
        double s = car.Drag + car.Seats + EngineSum(car.Engine);
        foreach (var wheel in car.Wheels) s += wheel.Pressure[0] + wheel.Pressure[1] + wheel.Id + wheel.Lugs[0];
        return s;
    }

    public static double EngineSum(Engine e) => e.Power + e.Cylinders[0] + e.Cylinders[1] + e.Cylinders[2] + e.Gear + e.Tune + (int)e.Fuel;
}

public class NestedGenomeTests
{
    private const int EngineSize = 40, WheelSize = 32, CarOwn = 8, CarSize = CarOwn + EngineSize + 4 * WheelSize;

    // ---- layout ---------------------------------------------------------------------------------------

    [Fact]
    public void Record_size_is_the_sum_of_the_parts()
    {
        Assert.Equal(EngineSize, Engine.RecordSize);
        Assert.Equal(WheelSize, Wheel.RecordSize);
        Assert.Equal(CarSize, Car.RecordSize);
        Assert.Equal(176, Car.RecordSize);
        Assert.Equal(3 * Car.RecordSize + Engine.RecordSize, Fleet.RecordSize);
        Assert.Equal(0, Fleet.RecordSize % 8);
        Assert.Equal(64 * 4, Cells.RecordSize);
        Assert.Equal(Cells.RecordSize * (1 + 1 + 1 + 1 + 2), FactorHolder.RecordSize);
    }

    [Fact]
    public void Gene_count_and_the_heuristic_are_sums_over_every_child()
    {
        // Engine: D 7 (1 + 3 + 1 + binary + enum), U 16 (1 + 3 + 1 + 10 bits + enum). Wheel: D 8 (2 + 1 + 5), U 4 (2 + 1 + one permutation).
        Assert.Equal(16, Engine.GeneCount);
        Assert.Equal(4, Wheel.GeneCount);
        Assert.Equal(2 + Engine.GeneCount + 4 * Wheel.GeneCount, Car.GeneCount);
        Assert.Equal(3 * Car.GeneCount + Engine.GeneCount, Fleet.GeneCount);

        var o = Car.RecommendedOptions;
        Assert.Equal(200, o.PopulationSize);       // 10 x D = 410, capped; D = 2 + 7 + 4 * 8 = 41
        Assert.Equal(2100, o.MaxGenerations);      // 50 x 41 = 2050, rounded up to 100
        // U = 2 + 16 + 4 * 4; B = 13 BLX reals (Drag, Power, 3 Cylinders, 4 x 2 Pressure) count twice.
        Assert.Equal(1f / 47, Assert.IsType<FixedRate>(o.MutationRate).Value);
        Assert.Equal(200, Fleet.RecommendedOptions.PopulationSize); // 10 x (3 * 41 + 7) = 1300, clamped
    }

    /// <summary>The bits (byte * 8 + bit) a single write changed in a zeroed record.</summary>
    private static HashSet<int> Touched(Action<Car> write)
    {
        var store = PopulationStorage.For<Car>(1);
        write(store.View<Car>(0));
        var bits = new HashSet<int>();
        var bytes = store.RecordBytes(0);
        for (int i = 0; i < bytes.Length; i++)
            for (int b = 0; b < 8; b++)
                if ((bytes[i] >> b & 1) != 0) bits.Add(i * 8 + b);
        return bits;
    }

    [Fact]
    public void No_two_members_share_a_bit()
    {
        var writes = new List<(string Name, Action<Car> Write, int From, int To)>
        {
            ("Drag", c => c.Drag = 0.7f, 0, CarOwn),
            ("Seats", c => c.Seats = 77, 0, CarOwn),
            ("Engine.Power", c => c.Engine.Power = 0.7f, CarOwn, CarOwn + EngineSize),
            ("Engine.Cylinders", c => { c.Engine.Cylinders[0] = 1; c.Engine.Cylinders[1] = 2; c.Engine.Cylinders[2] = 3; }, CarOwn, CarOwn + EngineSize),
            ("Engine.Gear", c => c.Engine.Gear = 7, CarOwn, CarOwn + EngineSize),
            ("Engine.Tune", c => { var e = c.Engine; e.Tune = 0.9f; }, CarOwn, CarOwn + EngineSize),
            ("Engine.Fuel", c => { var e = c.Engine; e.Fuel = Fuel.Electric; }, CarOwn, CarOwn + EngineSize),
        };
        for (int w = 0; w < 4; w++)
        {
            int index = w, from = CarOwn + EngineSize + w * WheelSize, to = from + WheelSize;
            writes.Add(($"Wheels[{w}].Pressure", c => { c.Wheels[index].Pressure[0] = 0.3f; c.Wheels[index].Pressure[1] = 0.6f; }, from, to));
            writes.Add(($"Wheels[{w}].Id", c => c.Wheels[index].Id = 3, from, to));
            writes.Add(($"Wheels[{w}].Lugs", c => { c.Wheels[index].Lugs[0] = 4; c.Wheels[index].Lugs[1] = 3; c.Wheels[index].Lugs[2] = 2; }, from, to));
        }

        var seen = new Dictionary<int, string>();
        foreach (var (name, write, from, to) in writes)
        {
            var bits = Touched(write);
            Assert.NotEmpty(bits);
            foreach (int bit in bits)
            {
                Assert.InRange(bit / 8, from, to - 1); // inside the member's own block
                Assert.False(seen.TryGetValue(bit, out string? other), $"{name} and {other} share bit {bit}");
                seen[bit] = name;
            }
        }
    }

    private static void WriteAll(Car car, int k)
    {
        car.Drag = 0.001f * k;
        car.Seats = k;
        WriteEngine(car.Engine, k + 1);
        for (int w = 0; w < car.Wheels.Length; w++) WriteWheel(car.Wheels[w], k + 10 + w);
    }

    private static void WriteEngine(Engine e, int k)
    {
        e.Power = 0.01f * k;
        for (int i = 0; i < 3; i++) e.Cylinders[i] = k + i / 4.0;
        e.Gear = k % 10;
        e.Tune = 0.5f + 0.001f * k;
        e.Fuel = (Fuel)(k % 3);
    }

    private static void WriteWheel(Wheel wheel, int k)
    {
        wheel.Pressure[0] = 0.01f * k;
        wheel.Pressure[1] = 0.02f * k;
        wheel.Id = k % 4;
        for (int i = 0; i < 5; i++) wheel.Lugs[i] = (i + k) % 5;
    }

    private static void ReadAll(Car car, int k)
    {
        Assert.Equal(0.001f * k, car.Drag);
        Assert.Equal(k, car.Seats);
        ReadEngine(car.Engine, k + 1);
        for (int w = 0; w < car.Wheels.Length; w++) ReadWheel(car.Wheels[w], k + 10 + w);
    }

    private static void ReadEngine(Engine e, int k)
    {
        Assert.Equal(0.01f * k, e.Power);
        for (int i = 0; i < 3; i++) Assert.Equal(k + i / 4.0, e.Cylinders[i]);
        Assert.Equal(k % 10, e.Gear);
        Assert.Equal(0.5f + 0.001f * k, e.Tune, 2e-3f);
        Assert.Equal((Fuel)(k % 3), e.Fuel);
    }

    private static void ReadWheel(Wheel wheel, int k)
    {
        Assert.Equal(0.01f * k, wheel.Pressure[0]);
        Assert.Equal(0.02f * k, wheel.Pressure[1]);
        Assert.Equal(k % 4, wheel.Id);
        for (int i = 0; i < 5; i++) Assert.Equal((i + k) % 5, wheel.Lugs[i]);
    }

    [Fact]
    public void Distinct_values_in_every_lane_read_back_and_neighbours_stay_untouched()
    {
        var store = PopulationStorage.For<Car>(3);
        WriteAll(store.View<Car>(0), 11);
        WriteAll(store.View<Car>(1), 23);
        WriteAll(store.View<Car>(2), 37);
        ReadAll(store.View<Car>(0), 11);
        ReadAll(store.View<Car>(1), 23);
        ReadAll(store.View<Car>(2), 37);

        // Rewriting the middle individual leaves its neighbours exactly as they were.
        var before0 = store.RecordBytes(0).ToArray();
        var before2 = store.RecordBytes(2).ToArray();
        WriteAll(store.View<Car>(1), 41);
        ReadAll(store.View<Car>(1), 41);
        Assert.Equal(before0, store.RecordBytes(0).ToArray());
        Assert.Equal(before2, store.RecordBytes(2).ToArray());
    }

    [Fact]
    public void Views_write_through_to_the_parents_record_at_the_baked_offsets()
    {
        var store = PopulationStorage.For<Car>(2);
        var car = store.View<Car>(1);
        car.Engine.Gear = 5;
        car.Wheels[2].Id = 3;

        // The same bytes seen as a standalone child at the offset the generator chose.
        var engine = Engine.Create(ref System.Runtime.CompilerServices.Unsafe.Add(ref store.Record(1), CarOwn));
        Assert.Equal(5, engine.Gear);
        var wheel = Wheel.Create(ref System.Runtime.CompilerServices.Unsafe.Add(ref store.Record(1), CarOwn + EngineSize + 2 * WheelSize));
        Assert.Equal(3, wheel.Id);
        wheel.Id = 1;
        Assert.Equal(1, car.Wheels[2].Id);
        Assert.Equal(0, store.View<Car>(0).Engine.Gear);
    }

    [Fact]
    public void Several_levels_and_parents_made_only_of_nested_genomes_work()
    {
        var store = PopulationStorage.For<Fleet>(2);
        var fleet = store.View<Fleet>(1);
        for (int c = 0; c < 3; c++) WriteAll(fleet.Cars[c], 20 + c);
        WriteEngine(fleet.Spare, 5);
        for (int c = 0; c < 3; c++) ReadAll(fleet.Cars[c], 20 + c);
        ReadEngine(fleet.Spare, 5);
        Assert.All(store.RecordBytes(0).ToArray(), b => Assert.Equal(0, b));

        var rng = new Rng(1);
        Fleet.Randomize(fleet, ref rng);
        foreach (var car in fleet.Cars) AssertCarInDomain(car);
        AssertEngineInDomain(fleet.Spare);
    }

    // ---- GenomeSpan -------------------------------------------------------------------------------------

    [Fact]
    public void Genome_span_checks_bounds_and_enumerates_without_copying()
    {
        var store = PopulationStorage.For<Car>(1);
        var wheels = store.View<Car>(0).Wheels;
        Assert.Equal(4, wheels.Length);
        Assert.Throws<IndexOutOfRangeException>(() => { _ = store.View<Car>(0).Wheels[4]; });
        Assert.Throws<IndexOutOfRangeException>(() => { _ = store.View<Car>(0).Wheels[-1]; });

        int i = 0;
        foreach (var wheel in wheels) wheel.Id = i++;
        Assert.Equal(4, i);
        for (int k = 0; k < 4; k++) Assert.Equal(k, wheels[k].Id);
        int sum = 0;
        foreach (var wheel in store.View<Car>(0).Wheels) sum += wheel.Id;
        Assert.Equal(0 + 1 + 2 + 3, sum);
    }

    // ---- operators --------------------------------------------------------------------------------------

    private static void AssertEngineInDomain(Engine e)
    {
        Assert.InRange(e.Power, 0f, 1f);
        foreach (double c in e.Cylinders) Assert.InRange(c, -5.0, 5.0);
        Assert.InRange(e.Gear, 0, 9);
        Assert.InRange(e.Tune, 0f, 1f);
        Assert.True(Enum.IsDefined(e.Fuel));
    }

    private static void AssertWheelInDomain(Wheel w)
    {
        foreach (float p in w.Pressure) Assert.InRange(p, 0f, 1f);
        Assert.InRange(w.Id, 0, 3);
        Assert.Equal(new[] { 0, 1, 2, 3, 4 }, w.Lugs.ToArray().OrderBy(x => x).ToArray());
    }

    private static void AssertCarInDomain(Car car)
    {
        Assert.InRange(car.Drag, 0f, 1f);
        Assert.InRange(car.Seats, 0, 100);
        AssertEngineInDomain(car.Engine);
        foreach (var wheel in car.Wheels) AssertWheelInDomain(wheel);
    }

    [Fact]
    public void Randomize_fills_every_nested_gene_inside_its_domain()
    {
        var store = PopulationStorage.For<Car>(50);
        var rng = new Rng(3);
        for (int i = 0; i < 50; i++)
        {
            var car = store.View<Car>(i);
            Car.Randomize(car, ref rng);
            AssertCarInDomain(car);
        }
        // Randomized, and not the same everywhere.
        Assert.NotEqual(store.View<Car>(0).Engine.Power, store.View<Car>(1).Engine.Power);
        Assert.NotEqual(store.View<Car>(0).Wheels[0].Pressure[0], store.View<Car>(0).Wheels[1].Pressure[0]);
    }

    [Fact]
    public void Domains_hold_after_many_generations_with_selection_pushing_against_the_edges()
    {
        var ga = new GeneticAlgorithm<Car>(new CarEdges(), o => o with { Seed = 5, PopulationSize = 120, Parallel = false });
        ga.Run(150);
        for (int i = 0; i < ga.Options.PopulationSize; i++) AssertCarInDomain(ga[i]);
        AssertCarInDomain(ga.Best);
        // It really searched: the top of the domains was reached.
        Assert.True(ga.BestFitness > 0.8 * (1 + 100 + 1 + 15 + 9 + 1 + 2 + 4 * (2 + 3 + 4)), $"{ga.BestFitness}");
    }

    [Fact]
    public void Crossover_takes_values_from_both_parents_in_every_block()
    {
        var store = PopulationStorage.For<MixParent>(3);
        foreach (var parent in new[] { (Index: 0, Value: 1), (Index: 1, Value: 2) })
        {
            var g = store.View<MixParent>(parent.Index);
            g.One.V.Fill(parent.Value);
            foreach (var m in g.Many) m.V.Fill(parent.Value);
        }

        var rng = new Rng(9);
        var seenFrom = new HashSet<(int Block, int Value)>();
        for (int trial = 0; trial < 20; trial++)
        {
            MixParent.Crossover(store.View<MixParent>(0), store.View<MixParent>(1), store.View<MixParent>(2), ref rng);
            var child = store.View<MixParent>(2);
            foreach (int v in child.One.V) { Assert.InRange(v, 1, 2); seenFrom.Add((0, v)); }
            for (int m = 0; m < 3; m++)
                foreach (int v in child.Many[m].V) { Assert.InRange(v, 1, 2); seenFrom.Add((1 + m, v)); }
        }
        for (int block = 0; block < 4; block++)
        {
            Assert.Contains((block, 1), seenFrom);
            Assert.Contains((block, 2), seenFrom);
        }
    }

    [Fact]
    public void Custom_operators_inside_children_are_called()
    {
        var store = PopulationStorage.For<BoostedHolder>(3);
        var rng = new Rng(1);
        BoostedHolder.Mutate(store.View<BoostedHolder>(0), 0.5f, ref rng);
        var m = store.View<BoostedHolder>(0);
        Assert.All(m.One.X.ToArray(), x => Assert.Equal(1f, x));   // ToMax ran in the single child
        foreach (var many in m.Many) Assert.All(many.X.ToArray(), x => Assert.Equal(1f, x)); // and in each child of the span
        Assert.All(m.Frozen.X.ToArray(), x => Assert.Equal(0f, x)); // factor 0: never called

        // TakeB copies parent B in every child, whatever the parent's own gene does.
        var a = store.View<BoostedHolder>(1);
        var b = store.View<BoostedHolder>(2);
        a.One.X.Fill(0.2f); b.One.X.Fill(0.8f);
        foreach (var x in a.Many) x.X.Fill(0.2f);
        foreach (var x in b.Many) x.X.Fill(0.8f);
        a.Frozen.X.Fill(0.2f); b.Frozen.X.Fill(0.8f);
        var childStore = PopulationStorage.For<BoostedHolder>(1);
        BoostedHolder.Crossover(a, b, childStore.View<BoostedHolder>(0), ref rng);
        var child = childStore.View<BoostedHolder>(0);
        Assert.All(child.One.X.ToArray(), x => Assert.Equal(0.8f, x));
        foreach (var many in child.Many) Assert.All(many.X.ToArray(), x => Assert.Equal(0.8f, x));
        Assert.All(child.Frozen.X.ToArray(), x => Assert.Equal(0.8f, x)); // crossover still applies to a frozen child
    }

    private static int[] MutatedCounts(float rate, bool useSkip, int trials, ulong seed)
    {
        var store = PopulationStorage.For<FactorHolder>(1);
        var rng = new Rng(seed);
        var totals = new int[6];
        for (int t = 0; t < trials; t++)
        {
            store.RecordBytes(0).Clear();
            var g = store.View<FactorHolder>(0);
            if (useSkip) FactorHolder.Mutate(g, new GeometricSkip(rate), ref rng);
            else FactorHolder.Mutate(g, rate, ref rng);
            int Count(Cells c) { int n = 0; foreach (int v in c.V) if (v != 0) n++; return n; }
            totals[0] += Count(g.Plain);
            totals[1] += Count(g.Half);
            totals[2] += Count(g.Frozen);
            totals[3] += Count(g.Quad);
            totals[4] += Count(g.HalfMany[0]);
            totals[5] += Count(g.HalfMany[1]);
        }
        return totals;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Rate_factor_scales_the_rate_passed_to_the_child(bool useSkip)
    {
        const int trials = 300;
        var counts = MutatedCounts(0.4f, useSkip, trials, 11);
        double perScalar(int total) => total / (double)(trials * 64);
        Assert.InRange(perScalar(counts[0]), 0.38, 0.42);   // rate
        Assert.InRange(perScalar(counts[1]), 0.18, 0.22);   // rate x 0.5
        Assert.Equal(0, counts[2]);                          // factor 0: no mutate call at all
        Assert.Equal(trials * 64, counts[3]);                // min(1, 0.4 x 4) = 1: every scalar
        Assert.InRange(perScalar(counts[4]), 0.18, 0.22);   // a span shares one factor
        Assert.InRange(perScalar(counts[5]), 0.18, 0.22);
    }

    [Fact]
    public void Rate_and_skip_overloads_agree()
    {
        foreach (float rate in new[] { 0f, 0.003f, 0.05f, 0.4f, 1f })
        {
            for (ulong seed = 1; seed <= 3; seed++)
            {
                Assert.Equal(MutatedCounts(rate, false, 20, seed), MutatedCounts(rate, true, 20, seed));
                AssertOverloadsAgree<Car>(rate, seed);
                AssertOverloadsAgree<Fleet>(rate, seed);
                AssertOverloadsAgree<FactorHolder>(rate, seed);
            }
        }
    }

    private static void AssertOverloadsAgree<T>(float rate, ulong seed) where T : IGenome<T>, allows ref struct
    {
        var store = PopulationStorage.For<T>(2);
        var init = new Rng(seed, 7, 0);
        T.Randomize(store.View<T>(0), ref init);
        store.CopyTo(0, store, 1);
        var rngA = new Rng(seed, 8, 0);
        var rngB = new Rng(seed, 8, 0);
        T.Mutate(store.View<T>(0), rate, ref rngA);
        T.Mutate(store.View<T>(1), new GeometricSkip(rate), ref rngB);
        Assert.Equal(store.RecordBytes(0).ToArray(), store.RecordBytes(1).ToArray());
        Assert.Equal(rngA.NextUInt64(), rngB.NextUInt64());
    }

    [Fact]
    public void Mutation_changes_nested_genes_and_keeps_them_valid()
    {
        var store = PopulationStorage.For<Car>(1);
        var rng = new Rng(4);
        var car = store.View<Car>(0);
        Car.Randomize(car, ref rng);
        var before = store.RecordBytes(0).ToArray();
        for (int i = 0; i < 200; i++)
        {
            Car.Mutate(car, 0.2f, ref rng);
            AssertCarInDomain(car);
        }
        Assert.NotEqual(before, store.RecordBytes(0).ToArray());
    }

    [Fact]
    public void To_string_shows_nested_genomes()
    {
        var store = PopulationStorage.For<Car>(1);
        var car = store.View<Car>(0);
        car.Engine.Gear = 7;
        car.Wheels[1].Id = 2;
        string text = car.ToString();
        Assert.StartsWith("Car { Drag = 0, Seats = 0, Engine = Engine { ", text);
        Assert.Contains("Gear = 7", text);
        Assert.Contains(", Wheels = [Wheel { ", text);
        Assert.Equal(4, text.Split("Wheel { ").Length - 1);
        Assert.EndsWith("}] }", text);
    }

    // ---- engine -----------------------------------------------------------------------------------------

    [Fact]
    public void Sample_car_problem_reaches_its_known_optimum_with_a_fixed_seed()
    {
        var ga = new GeneticAlgorithm<SampleCar>(new SampleCarProblem(), o => o with { Seed = 8 });
        var reason = ga.Run(stop: g => g.BestFitness < 1e-3);
        Assert.Equal(StopReason.Condition, reason);
        var car = ga.Best;
        Assert.Equal(0.3, car.Drag, 0.02);
        Assert.Equal(250, car.Engine.Power, 10.0);
        Assert.Equal(2.5, car.Engine.Displacement, 0.15);
        for (int i = 0; i < 4; i++)
        {
            Assert.Equal(2.2 + 0.1 * i, car.Wheels[i].Pressure, 0.06);
            Assert.Equal(-1.5, car.Wheels[i].Camber, 0.3);
        }
    }

    [Fact]
    public void Parallel_equals_sequential()
    {
        var serial = new GeneticAlgorithm<Car>(new CarEdges(), o => o with { Seed = 2, PopulationSize = 200, Parallel = false });
        var parallel = new GeneticAlgorithm<Car>(new CarEdges(), o => o with { Seed = 2, PopulationSize = 200, Parallel = true });
        serial.Run(40);
        parallel.Run(40);
        Assert.Equal(serial.Scores.ToArray(), parallel.Scores.ToArray());
        Assert.Equal(serial.Best.ToString(), parallel.Best.ToString());
        for (int i = 0; i < 200; i++) Assert.Equal(serial[i].ToString(), parallel[i].ToString());
    }

    // ---- generator --------------------------------------------------------------------------------------

    private const string ChildE = "[Genome] public readonly ref partial struct E { [Gene] public partial ref float X { get; } } ";

    public static TheoryData<string, string> InvalidNested => new()
    {
        { "GA045", ChildE + "[Genome] public ref partial struct P { [Gene] public partial E C { get; set; } }" },
        { "GA045", ChildE + "[Genome] public ref partial struct P { [Gene] public partial ref E C { get; } }" },
        { "GA045", ChildE + "[Genome] public ref partial struct P { [Gene(Length = 2)] public partial Span<E> C { get; } }" },
        { "GA045", ChildE + "[Genome] public ref partial struct P { [Gene] public partial GenomeSpan<E> C { get; } }" },
        { "GA045", ChildE + "[Genome] public ref partial struct P { [Gene(Length = 0)] public partial GenomeSpan<E> C { get; } }" },
        { "GA045", ChildE + "[Genome] public ref partial struct P { [Gene(Length = -3)] public partial GenomeSpan<E> C { get; } }" },
        { "GA045", ChildE + "[Genome] public ref partial struct P { [Gene(Length = 2)] public partial E C { get; } }" },
        { "GA045", ChildE + "[Genome] public ref partial struct P { [Gene(Length = 1)] public partial E C { get; } }" },
        { "GA045", ChildE + "[Genome] public ref partial struct P { [Binary, Gene] public partial E C { get; } }" },
        { "GA045", ChildE + "[Genome] public ref partial struct P { [Permutation, Gene(Length = 2)] public partial E C { get; } }" },
        { "GA045", ChildE + "[Genome] public ref partial struct P { [Gene, Domain(0, 1)] public partial E C { get; } }" },
        { "GA045", ChildE + "[Genome] public ref partial struct P { [Gene(Length = 1 << 30)] public partial GenomeSpan<E> C { get; } }" },
        { "GA045", "[Genome] public partial struct E { [Gene] public partial ref float X { get; } } [Genome] public ref partial struct P { [Gene] public partial E C { get; } }" },
        { "GA045", "[Genome] public ref partial struct E { [Gene] public partial ref float X { get; } public void Mutate() { } } [Genome] public ref partial struct P { [Gene] public partial E C { get; } }" },
        { "GA045", "public ref struct Plain { } [Genome] public ref partial struct P { [Gene(Length = 2)] public partial GenomeSpan<Plain> C { get; } }" },
        { "GA045", "[Genome] public ref partial struct P { [Gene] public partial GA.Tests.Engine C { get; } }" }, // another assembly
        { "GA045", "[Genome] public ref partial struct P { [Gene(Length = 2)] public partial GenomeSpan<GA.Tests.Wheel> C { get; } }" },
        { "GA012", ChildE + "[Genome] public ref partial struct P { [Gene, GaussianMutation] public partial E C { get; } }" },
        { "GA012", ChildE + "[Genome] public ref partial struct P { [Gene, UniformCrossover] public partial E C { get; } }" },
        { "GA012", ChildE + "[Genome] public ref partial struct P { [Gene(Length = 2), SwapMutation] public partial GenomeSpan<E> C { get; } }" },
        { "GA042", ChildE + "[Genome] public ref partial struct P { [Gene(MutationRateFactor = -1)] public partial E C { get; } }" },
        { "GA046", "[Genome] public ref partial struct P { [Gene] public partial ref float X { get; } [Gene] public partial P Self { get; } }" },
        { "GA046", "[Genome] public ref partial struct P { [Gene(Length = 2)] public partial GenomeSpan<P> Self { get; } }" },
        { "GA046", "[Genome] public ref partial struct A { [Gene] public partial B B { get; } } [Genome] public ref partial struct B { [Gene] public partial A A { get; } [Gene] public partial ref float X { get; } }" },
        { "GA046", "[Genome] public ref partial struct A { [Gene] public partial B B { get; } } [Genome] public ref partial struct B { [Gene(Length = 2)] public partial GenomeSpan<C> C { get; } } [Genome] public ref partial struct C { [Gene] public partial A A { get; } }" },
    };

    [Theory]
    [MemberData(nameof(InvalidNested))]
    public void Reports_diagnostic(string id, string source)
    {
        var result = Run(source);
        Assert.Contains(result.GeneratorDiagnostics, d => d.Id == id);
    }

    [Theory]
    [InlineData(ChildE + "[Genome] public ref partial struct P { [Gene] public partial E C { get; set; } [Gene] public partial ref float X { get; } }")]
    [InlineData(ChildE + "[Genome] public ref partial struct P { [Gene(Length = 2), Binary] public partial GenomeSpan<E> C { get; } }")]
    [InlineData(ChildE + "[Genome] public ref partial struct P { [Gene, Domain(0, 1), GaussianMutation, UniformCrossover] public partial E C { get; } }")]
    [InlineData(ChildE + "[Genome] public ref partial struct P { [Gene] public partial GenomeSpan<E> C { get; } [Gene] public partial ref float X { get; } }")]
    [InlineData(ChildE + "[Genome] public ref partial struct P { [Gene(Length = 1 << 30)] public partial GenomeSpan<E> C { get; } [Gene] public partial ref float X { get; } }")]
    [InlineData("[Genome] public ref partial struct P { [Gene] public partial ref float X { get; } [Gene] public partial P Self { get; } [Gene(Length = 2)] public partial GenomeSpan<P> Many { get; } }")]
    [InlineData("[Genome] public ref partial struct A { [Gene] public partial B B { get; } [Gene] public partial ref float X { get; } } [Genome] public ref partial struct B { [Gene] public partial A A { get; } [Gene] public partial ref float X { get; } }")]
    public void Invalid_nested_genes_are_stubs_and_cause_no_compiler_errors(string source)
    {
        var result = Run(source);
        Assert.NotEmpty(result.GeneratorDiagnostics);
        Assert.Empty(result.CompilationErrors);
    }

    [Fact]
    public void A_child_with_invalid_genes_reports_its_diagnostics_once_and_the_parent_stays_valid()
    {
        var result = Run("""
            [Genome] public readonly ref partial struct Bad
            {
                [Gene] public partial ref decimal Broken { get; }
                [Gene, Domain(0, 1)] public partial ref float Fine { get; }
            }
            [Genome] public readonly ref partial struct Mid { [Gene] public partial Bad Inner { get; } }
            [Genome] public readonly ref partial struct Top { [Gene] public partial Mid M { get; } [Gene(Length = 2)] public partial GenomeSpan<Bad> Many { get; } }
            """);
        Assert.Single(result.GeneratorDiagnostics, d => d.Id == "GA007");
        Assert.DoesNotContain(result.GeneratorDiagnostics, d => d.Id is "GA045" or "GA046");
        Assert.Empty(result.CompilationErrors);
        // Bad is 4 bytes of float padded to 8; Mid holds one, Top holds Mid and two more.
        Assert.Contains("public static int RecordSize => 8;", result.Sources.Single(s => s.Contains("ref partial struct Bad")));
        Assert.Contains("return 24;", result.Sources.Single(s => s.Contains("ref partial struct Top")));
    }

    [Fact]
    public void Recursion_through_other_genomes_does_not_overflow_the_stack_and_the_unrelated_parent_is_fine()
    {
        // Top -> B -> C -> B: B and C contain themselves; Top does not, but B is useless as a child.
        var result = Run("""
            [Genome] public ref partial struct Top { [Gene] public partial B Child { get; } [Gene] public partial ref float X { get; } }
            [Genome] public ref partial struct B { [Gene] public partial C Child { get; } [Gene] public partial ref float X { get; } }
            [Genome] public ref partial struct C { [Gene] public partial B Child { get; } [Gene] public partial ref float X { get; } }
            """);
        Assert.Equal(2, result.GeneratorDiagnostics.Count(d => d.Id == "GA046"));
        Assert.Empty(result.CompilationErrors);
    }

    [Fact]
    public void Nesting_beyond_the_depth_limit_is_diagnosed_not_followed()
    {
        string chain(int n) => string.Concat(Enumerable.Range(0, n).Select(i =>
            $"[Genome] public ref partial struct G{i} {{ [Gene] public partial ref float X {{ get; }} " +
            (i + 1 < n ? $"[Gene] public partial G{i + 1} Next {{ get; }} " : "") + "} "));

        var ok = Run(chain(8));
        Assert.Empty(ok.GeneratorDiagnostics);
        Assert.Empty(ok.CompilationErrors);
        // Each level is a float padded to 8 bytes plus the next level; the last one has no child.
        Assert.Contains("public static int RecordSize => 8;", ok.Sources.Single(s => s.Contains("ref partial struct G7 ")));
        Assert.Contains("return 64;", ok.Sources.Single(s => s.Contains("ref partial struct G0 ")));

        var deep = Run(chain(60));
        Assert.Contains(deep.GeneratorDiagnostics, d => d.Id == "GA046");
        Assert.Empty(deep.CompilationErrors);
    }

    [Fact]
    public void Generated_docs_list_nested_members_with_their_bytes()
    {
        var result = Run(ChildE + """
            [Genome] public readonly ref partial struct P
            {
                [Gene] public partial ref float Own { get; }
                [Gene] public partial E One { get; }
                [Gene(Length = 3, MutationRateFactor = 0.5)] public partial GenomeSpan<E> Many { get; }
            }
            """);
        Assert.Empty(result.GeneratorDiagnostics);
        Assert.Empty(result.CompilationErrors);
        string g = result.Sources.Single(s => s.Contains("ref partial struct P"));
        Assert.Contains("bytes [8, 16)", g);
        Assert.Contains("bytes [16, 40)", g);
        Assert.Contains("E (8 bytes)", g);
        Assert.Contains("GenomeSpan<E>, 3 × E (8 bytes each, 24 in all)", g);
        Assert.Contains("/// Storage    bytes [16, 40) of the record", g);
        Assert.Contains("nested One at byte 8 (8 bytes), nested Many at byte 16 (24 bytes); 40 bytes in all", g);
        Assert.Contains("MutationRateFactor = 0.5: E is mutated with rate min(1, mutation rate × 0.5)", g);
        Assert.Contains("D and U include One, Many × 3: each child counts in full", g);
    }

    [Fact]
    public void Genomes_without_nested_members_do_not_mention_nesting()
    {
        var result = Run(ValidSourceWithoutNesting);
        string g = result.Sources.Single();
        Assert.DoesNotContain("nested", g, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("GenomeSpan", g);
        Assert.Contains("public static int RecordSize => 8;", g);
    }

    private const string ValidSourceWithoutNesting = "[Genome] public readonly ref partial struct Flat { [Gene] public partial ref float X { get; } }";

    // ---- incremental generation ---------------------------------------------------------------------------

    private static string GeneratedFor(GeneratorDriver driver, string typeName) =>
        driver.GetRunResult().GeneratedTrees.Single(t => t.ToString().Contains($"ref partial struct {typeName} ")).ToString();

    [Fact]
    public void Editing_a_child_in_another_file_regenerates_the_parent()
    {
        var parseOptions = new CSharpParseOptions(LanguageVersion.Preview);
        SyntaxTree Tree(string text, string path) => CSharpSyntaxTree.ParseText("using System; using GA;\n" + text, parseOptions, path: path);
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Select(p => MetadataReference.CreateFromFile(p)).Append(MetadataReference.CreateFromFile(typeof(GenomeAttribute).Assembly.Location)).ToArray();

        var parent = Tree("[Genome] public readonly ref partial struct Parent { [Gene] public partial ref float Own { get; } [Gene(Length = 2)] public partial GenomeSpan<Child> Many { get; } }", "Parent.cs");
        var child = Tree("[Genome] public readonly ref partial struct Child { [Gene] public partial ref float X { get; } }", "Child.cs");
        var compilation = CSharpCompilation.Create("Test", [parent, child], references, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        GeneratorDriver driver = CSharpGeneratorDriver.Create([new GenomeGenerator().AsSourceGenerator()], parseOptions: parseOptions);
        driver = driver.RunGenerators(compilation);
        string first = GeneratedFor(driver, "Parent");
        Assert.Contains("return 24;", first); // own 8 + 2 x 8
        Assert.Contains("RecordSize != 8", first);

        // Child gains a double: 16 bytes. Only Child.cs changed.
        var bigger = Tree("[Genome] public readonly ref partial struct Child { [Gene] public partial ref float X { get; } [Gene] public partial ref double Y { get; } }", "Child.cs");
        compilation = compilation.ReplaceSyntaxTree(child, bigger);
        driver = driver.RunGenerators(compilation);
        string second = GeneratedFor(driver, "Parent");
        Assert.Contains("return 40;", second); // own 8 + 2 x 16
        Assert.Contains("RecordSize != 16", second);
        Assert.Contains("D and U include Many × 2", second);
        Assert.Contains("D = 5 decision variables", second); // 1 + 2 x 2

        // And back again.
        compilation = compilation.ReplaceSyntaxTree(bigger, child);
        driver = driver.RunGenerators(compilation);
        Assert.Equal(first, GeneratedFor(driver, "Parent"));

        // Editing the child's operators changes nothing the parent bakes in.
        var tuned = Tree("[Genome] public readonly ref partial struct Child { [Gene, GaussianMutation(0.3)] public partial ref float X { get; } }", "Child.cs");
        compilation = compilation.ReplaceSyntaxTree(child, tuned);
        driver = driver.RunGenerators(compilation);
        Assert.Equal(first, GeneratedFor(driver, "Parent"));
    }

    // ---- allocation -------------------------------------------------------------------------------------

    [Collection("AllocationRegression")]
    public class Allocation
    {
        [Fact]
        public void Serial_step_with_nested_genomes_does_not_allocate()
        {
            var ga = new GeneticAlgorithm<Car>(new CarEdges(), o => o with { Seed = 1, PopulationSize = 200, Parallel = false });
            ga.Run(50); // JIT and tier up first

            long before = GC.GetAllocatedBytesForCurrentThread();
            ga.Run(300);
            Assert.Equal(0, (GC.GetAllocatedBytesForCurrentThread() - before) / 300);
        }
    }
}
