using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace GA.Tests;

public class LayoutAndAccessorTests
{
    [Fact]
    public void Record_holds_every_gene_without_gaps()
    {
        // doubles: 2 * Vec3 + bias = 7 (56 B); bits: ratio 12 + code 8 (range 207 needs 8 bits) + fine 40 = 60 (1 word, 8 B);
        // floats: 5 weights (20 B); ints: count + level = 2 (8 B). 92 B padded to 96.
        Assert.Equal(96, MixedGenome.RecordSize);
        Assert.Equal(7 + 60 + 5 + 2, MixedGenome.GeneCount);
    }

    [Fact]
    public void Accessors_write_through_to_population_storage()
    {
        var storage = PopulationStorage.For<MixedGenome>(3);
        var g = storage.View<MixedGenome>(1);

        g.Weights[4] = 1.5f;
        g.Positions[1] = new Vec3(0.1, 0.2, 0.3);
        g.Bias = -2.5;
        g.Count = 42;
        g.Level = -7;

        // Record of MixedGenome: bit word at 0, Positions at 8, Bias at 56, Weights at 64, Count at 84, Level at 88.
        var record = storage.RecordBytes(1);
        Assert.Equal(1.5f, MemoryMarshal.Cast<byte, float>(record[64..84])[4]);
        Assert.Equal([0.1, 0.2, 0.3, -2.5], MemoryMarshal.Cast<byte, double>(record[8..64])[3..7].ToArray());
        Assert.Equal([42, -7], MemoryMarshal.Cast<byte, int>(record[84..92]).ToArray());
        Assert.All(storage.RecordBytes(0).ToArray(), b => Assert.Equal(0, b)); // neighbours untouched
        Assert.All(storage.RecordBytes(2).ToArray(), b => Assert.Equal(0, b));
    }

    [Fact]
    public unsafe void Each_individual_is_one_aligned_record()
    {
        var storage = PopulationStorage.For<MixedGenome>(3);
        Assert.Equal(0, (nint)Unsafe.AsPointer(ref storage.Record(0)) % 64);
        Assert.Equal(MixedGenome.RecordSize, (int)Unsafe.ByteOffset(ref storage.Record(0), ref storage.Record(1)));

        // Binary genes land in the bit word at byte 0, before every other gene.
        var g = storage.View<MixedGenome>(1);
        g.Code = 123;
        Assert.NotEqual(0ul, MemoryMarshal.Read<ulong>(storage.RecordBytes(1)));
        Assert.Equal(0ul, MemoryMarshal.Read<ulong>(storage.RecordBytes(0)));

        storage.CopyTo(1, storage, 2);
        Assert.True(storage.RecordBytes(1).SequenceEqual(storage.RecordBytes(2)));
        Assert.Equal(123, storage.View<MixedGenome>(2).Code);
        Assert.Throws<ArgumentOutOfRangeException>(() => storage.Record(3));
        Assert.Throws<ArgumentException>(() => storage.View<Sphere>(0)); // storage made for another genome
        Assert.Throws<ArgumentOutOfRangeException>(() => new PopulationStorage(12, 1)); // not a multiple of 8
    }

    [Fact]
    public void Binary_genes_round_trip_within_resolution()
    {
        var storage = PopulationStorage.For<MixedGenome>(1);
        var g = storage.View<MixedGenome>(0);

        g.Ratio = 0.3f;
        g.Code = 123;
        g.Fine = -0.123456789;

        Assert.Equal(0.3f, g.Ratio, 1f / 4095);
        Assert.Equal(123, g.Code);
        Assert.Equal(-0.123456789, g.Fine, 2.0 / ((1L << 40) - 1));

        g.Code = 1000; // clamped to the domain
        Assert.Equal(200, g.Code);
    }

    [Fact]
    public void ToString_lists_genes()
    {
        var storage = PopulationStorage.For<Sphere>(1);
        storage.View<Sphere>(0).X[0] = 1.5f;
        Assert.StartsWith("Sphere { X = [1.5, 0,", storage.View<Sphere>(0).ToString());
    }
}

public class EngineTests
{
    [Fact]
    public void Same_seed_gives_identical_runs_sequential_and_parallel()
    {
        var a = GeneticAlgorithm.Create<Sphere>(new GaOptions { PopulationSize = 300, Seed = 42, Parallel = false });
        var b = GeneticAlgorithm.Create<Sphere>(new GaOptions { PopulationSize = 300, Seed = 42, Parallel = true });
        a.Run(30);
        b.Run(30);
        Assert.Equal(a.Scores.ToArray(), b.Scores.ToArray());
    }

    [Fact]
    public void Elitism_never_loses_the_best()
    {
        var ga = GeneticAlgorithm.Create<Sphere>(new GaOptions { PopulationSize = 100, Seed = 7 });
        double previous = ga.BestFitness;
        for (int i = 0; i < 100; i++)
        {
            ga.Step();
            Assert.True(ga.BestFitness <= previous, $"generation {ga.Generation}: {ga.BestFitness} > {previous}");
            previous = ga.BestFitness;
        }
        Assert.True(previous < 0.1f, $"sphere did not converge: {previous}");
    }

    [Fact]
    public void Problem_maximizes_and_genes_stay_in_their_domains()
    {
        var problem = new SumProblem();
        var ga = new GeneticAlgorithm<MixedGenome>(problem, new GaOptions { PopulationSize = 200, Seed = 1 });
        double initial = ga.BestFitness;
        ga.Run(200);

        Assert.True(ga.BestFitness > initial);
        Assert.Equal(200 + 200 * 198, problem.Evaluations); // initial population, then every non-elite child
        for (int i = 0; i < ga.PopulationSize; i++)
        {
            var g = ga[i];
            Assert.All(g.Weights.ToArray(), w => Assert.InRange(w, -2f, 2f));
            foreach (var p in g.Positions)
            {
                Assert.InRange(p.X, -1, 1);
                Assert.InRange(p.Y, -1, 1);
                Assert.InRange(p.Z, -1, 1);
            }
            Assert.InRange(g.Bias, -3, 3);
            Assert.InRange(g.Count, 0, 50);
            Assert.InRange(g.Level, -10, 10);
            Assert.InRange(g.Ratio, 0f, 1f);
            Assert.InRange(g.Code, -7, 200);
            Assert.InRange(g.Fine, -1, 1);
        }
    }

    [Fact]
    public void One_problem_serves_several_genomes_with_their_own_goals()
    {
        var problem = new SumProblem();
        IProblem<Sphere> sphere = problem;
        IProblem<MixedGenome> mixed = problem;
        Assert.Equal(Goal.Minimize, sphere.Goal);
        Assert.Equal(Goal.Maximize, mixed.Goal);

        var ga = new GeneticAlgorithm<Sphere>(problem, new GaOptions { PopulationSize = 100, Seed = 3 });
        ga.Run(100);
        Assert.True(ga.BestFitness < 0.1f);
    }

    [Fact]
    public void Custom_operators_are_called()
    {
        var ga = GeneticAlgorithm.Create<CustomOps>(new GaOptions { PopulationSize = 50, Seed = 5, MutationRate = Rate.Fixed(1f), EliteCount = 0 });
        ga.Step();
        for (int i = 0; i < ga.PopulationSize; i++)
            Assert.All(ga[i].X.ToArray(), x => Assert.Equal(1f, x)); // ToMax fills with the domain maximum
    }

    [Fact]
    public void NaN_fitness_is_ranked_last()
    {
        var storage = PopulationStorage.For<Sphere>(2);
        storage.View<Sphere>(0).X[0] = float.NaN;
        var scores = new double[2];
        Sphere.DefaultProblem.Evaluate(storage, scores, 0, 2);
        Assert.Equal(double.NegativeInfinity, scores[0]);
        Assert.Equal(0.0, scores[1]);
    }
}

public class OptionsTests
{
    [Fact]
    public void Recommended_options_follow_genome_complexity()
    {
        // MixedGenome: D = 12 real + 2 integer + 3 binary genes = 17 variables; U = 14 scalars + 60 bits = 74 units;
        // B = 6 real scalars bred by BLX (Weights and Bias; the SBX Positions do not count).
        var o = MixedGenome.RecommendedOptions;
        Assert.Equal(170, o.PopulationSize);   // 10 x D
        Assert.Equal(1, o.EliteCount);         // 1%, at least 1
        Assert.Equal(Selection.Tournament(5), o.Selection);
        Assert.Equal(1f / 80, Assert.IsType<FixedRate>(o.MutationRate).Value, 1e-6f); // 1 / (U + B)
        Assert.Equal(0.9f, o.CrossoverRate);
        Assert.Equal(900, o.MaxGenerations);   // 50 x D = 850, rounded up to 100

        // Sphere: D = 8 -> 80 individuals, 400 generations; CustomOps: D = 4 -> both hit their lower clamps.
        Assert.Equal(80, Sphere.RecommendedOptions.PopulationSize);
        Assert.Equal(400, Sphere.RecommendedOptions.MaxGenerations);
        Assert.Equal(50, CustomOps.RecommendedOptions.PopulationSize);
        Assert.Equal(200, CustomOps.RecommendedOptions.MaxGenerations);
    }

    [Fact]
    public void Problem_options_methods_are_resolved_per_genome()
    {
        var problem = new SumProblem();
        Assert.Equal(77, ((IProblem<MixedGenome>)problem).CreateOptions().PopulationSize);

        var sphere = ((IProblem<Sphere>)problem).CreateOptions();
        Assert.Equal(123, sphere.PopulationSize);
        Assert.Equal(Sphere.RecommendedOptions.MaxGenerations, sphere.MaxGenerations); // built from the defaults
    }

    [Fact]
    public void Engine_uses_problem_options_unless_given_and_can_adjust_them()
    {
        var problem = new SumProblem();
        Assert.Equal(123, new GeneticAlgorithm<Sphere>(problem).PopulationSize);
        Assert.Equal(10, new GeneticAlgorithm<Sphere>(problem, new GaOptions { PopulationSize = 10 }).PopulationSize);

        var adjusted = new GeneticAlgorithm<Sphere>(problem, o => o with { Seed = 9 });
        Assert.Equal(123, adjusted.PopulationSize);
        Assert.Equal(9UL, adjusted.Options.Seed);

        Assert.Equal(Sphere.RecommendedOptions.PopulationSize, GeneticAlgorithm.Create<Sphere>().PopulationSize);
    }

    [Fact]
    public void Run_without_arguments_uses_max_generations()
    {
        var ga = GeneticAlgorithm.Create<Sphere>(o => o with { MaxGenerations = 7, Seed = 1 });
        ga.Run();
        Assert.Equal(7, ga.Generation);
    }

    [Fact]
    public void Hand_written_problems_default_to_the_genome_recommendation()
    {
        IProblem<Sphere> problem = new ManualProblem();
        Assert.Same(Sphere.RecommendedOptions, problem.CreateOptions());
    }

    private sealed class ManualProblem : IProblem<Sphere>
    {
        public Goal Goal => Goal.Minimize;
        public void Evaluate(PopulationStorage population, Span<double> scores, int start, int end) { }
    }
}

public class BitTests
{
    [Fact]
    public void Codec_round_trips_across_word_boundaries_without_touching_neighbours()
    {
        var rng = new Rng(11);
        for (int trial = 0; trial < 2000; trial++)
        {
            int count = 1 + rng.NextInt(64);
            int offset = rng.NextInt(192 - count);
            var bits = new ulong[3];
            for (int w = 0; w < 3; w++) bits[w] = rng.NextUInt64();
            var before = bits.ToArray();
            ulong value = rng.NextUInt64() & (count == 64 ? ~0UL : (1UL << count) - 1);

            BitCodec.Write(bits, offset, count, value);

            Assert.Equal(value, BitCodec.Read(bits, offset, count));
            for (int p = 0; p < 192; p++)
                if (p < offset || p >= offset + count)
                    Assert.Equal(Bit(before, p), Bit(bits, p));
        }
    }

    [Fact]
    public void Gray_code_round_trips()
    {
        var rng = new Rng(3);
        for (int i = 0; i < 1000; i++)
        {
            ulong v = rng.NextUInt64();
            Assert.Equal(v, BitCodec.FromGray(BitCodec.ToGray(v)));
        }
        Assert.Equal(1UL, ulong.PopCount(BitCodec.ToGray(127) ^ BitCodec.ToGray(128)));
    }

    public static TheoryData<string> Operators => ["Randomize", "Flip", "Uniform", "SinglePoint", "TwoPoint"];

    [Theory]
    [MemberData(nameof(Operators))]
    public void Operators_only_touch_their_bit_range(string op)
    {
        var rng = new Rng(99);
        for (int trial = 0; trial < 500; trial++)
        {
            int offset = rng.NextInt(150), count = 1 + rng.NextInt(192 - offset - 1);
            ulong[] a = [rng.NextUInt64(), rng.NextUInt64(), rng.NextUInt64()];
            ulong[] b = [rng.NextUInt64(), rng.NextUInt64(), rng.NextUInt64()];
            ulong[] child = [rng.NextUInt64(), rng.NextUInt64(), rng.NextUInt64()];
            var before = child.ToArray();

            switch (op)
            {
                case "Randomize": BitOperators.Randomize(child, offset, count, ref rng); break;
                case "Flip": BitOperators.Flip(child, offset, count, 0.5f, ref rng); break;
                case "Uniform": BitOperators.Uniform(a, b, child, offset, count, ref rng); break;
                case "SinglePoint": BitOperators.SinglePoint(a, b, child, offset, count, ref rng); break;
                case "TwoPoint": BitOperators.TwoPoint(a, b, child, offset, count, ref rng); break;
            }

            for (int p = 0; p < 192; p++)
            {
                bool inside = p >= offset && p < offset + count;
                if (!inside)
                    Assert.Equal(Bit(before, p), Bit(child, p));
                else if (op is "Uniform" or "SinglePoint" or "TwoPoint")
                    Assert.True(Bit(child, p) == Bit(a, p) || Bit(child, p) == Bit(b, p));
            }
        }
    }

    private static bool Bit(ulong[] bits, int p) => ((bits[p >> 6] >> (p & 63)) & 1) != 0;
}
