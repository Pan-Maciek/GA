using System.Diagnostics;
using System.Globalization;
using GA.Samples;

namespace GA.Benchmarks;

/// <summary>
/// Steady CPU load for an external profiler (perf, VTune, dotnet-trace). Repeats identical rounds (new engine,
/// fixed seed, fixed generations), so every run does the same work however far the population has converged.
/// </summary>
/// <remarks>
/// <code>
/// dotnet build -c Release GA.Benchmarks
/// GA=GA.Benchmarks/bin/Release/net11.0/GA.Benchmarks
/// $GA profile wide --pop 4096 --threads 1 --gens 200 --seconds 10
///
/// # counters, skipping startup and JIT (-D is in ms; the harness warms up for 3 s):
/// perf stat -D 3500 -e cycles:u,instructions:u,branch-misses:u,L1-dcache-load-misses:u $GA profile wide --threads 1
/// # hot methods (PerfMapEnabled writes /tmp/perf-PID.map; without W^X off, perf cannot match jitted code to it):
/// DOTNET_PerfMapEnabled=1 DOTNET_EnableWriteXorExecute=0 perf record -D 3500 -g -e cycles:u $GA profile wide --threads 1
/// </code>
/// The checksum covers every score of the final population: a pure optimisation must not change it.
/// </remarks>
public static class ProfileHarness
{
    private const double WarmupSeconds = 3;

    public static void Run(ReadOnlySpan<string> args)
    {
        string workload = args.Length > 0 ? args[0] : "";
        int pop = 4096, threads = 1, gens = 200;
        double seconds = 10;
        for (int i = 1; i + 1 < args.Length; i += 2)
        {
            string value = args[i + 1];
            switch (args[i])
            {
                case "--pop": pop = int.Parse(value, CultureInfo.InvariantCulture); break;
                case "--threads": threads = int.Parse(value, CultureInfo.InvariantCulture); break;
                case "--gens": gens = int.Parse(value, CultureInfo.InvariantCulture); break;
                case "--seconds": seconds = double.Parse(value, CultureInfo.InvariantCulture); break;
                default: throw new ArgumentException($"Unknown option {args[i]}.");
            }
        }

        GaOptions Configure(GaOptions o) => o with
        {
            Seed = 1,
            PopulationSize = pop,
            Parallel = threads > 1,
            MaxDegreeOfParallelism = threads,
        };

        switch (workload)
        {
            case "mixed": Loop(() => GeneticAlgorithm.Create<Mixed>(Configure), gens, seconds); break;
            case "wide": Loop(() => GeneticAlgorithm.Create<Wide>(Configure), gens, seconds); break;
            case "sbx": Loop(() => GeneticAlgorithm.Create<SbxWide>(Configure), gens, seconds); break;
            case "mutations": // 10% per gene: the default 1/genes would mutate about one gene per child
                Loop(() => GeneticAlgorithm.Create<Mutations>(o => Configure(o) with { MutationRate = Rate.Fixed(0.1f) }), gens, seconds);
                break;
            case "splat":
                var problem = new SplatProblem();
                Loop(() => new GeneticAlgorithm<SplatScene>(problem, Configure), gens, seconds);
                break;
            case "de":
                LoopDe(() => DifferentialEvolution.Create<Wide>(o => o with
                {
                    Seed = 1,
                    PopulationSize = pop,
                    Parallel = threads > 1,
                    MaxDegreeOfParallelism = threads,
                }), gens, seconds);
                break;
            case "ops": RunOps(seconds); break;
            default: throw new ArgumentException("Usage: profile mixed|wide|sbx|mutations|splat|de|ops [--pop N] [--threads N] [--gens N] [--seconds S]");
        }
    }

    private static void LoopDe<TGenome>(Func<DifferentialEvolution<TGenome>> create, int gens, double seconds)
        where TGenome : IGenome<TGenome>, allows ref struct
    {
        RoundsDe(create, gens, WarmupSeconds);
        var (individuals, elapsed, stepBytes, checksum) = RoundsDe(create, gens, seconds);
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{elapsed.TotalNanoseconds / individuals:F1} ns/individual (wall), {stepBytes} B allocated while stepping, checksum {checksum:X16}"));
    }

    private static (long Individuals, TimeSpan Elapsed, long StepBytes, ulong Checksum) RoundsDe<TGenome>(
        Func<DifferentialEvolution<TGenome>> create, int gens, double seconds)
        where TGenome : IGenome<TGenome>, allows ref struct
    {
        long individuals = 0, stepBytes = 0;
        var elapsed = TimeSpan.Zero;
        ulong checksum;
        var total = Stopwatch.StartNew();
        do
        {
            var de = create();
            long bytes = GC.GetTotalAllocatedBytes(precise: true);
            long start = Stopwatch.GetTimestamp();
            de.Run(gens);
            elapsed += Stopwatch.GetElapsedTime(start);
            stepBytes += GC.GetTotalAllocatedBytes(precise: true) - bytes;
            individuals += (long)gens * de.PopulationSize;

            checksum = 14695981039346656037UL;
            foreach (double score in de.Scores)
                checksum = (checksum ^ BitConverter.DoubleToUInt64Bits(score)) * 1099511628211UL;
        } while (total.Elapsed.TotalSeconds < seconds);
        return (individuals, elapsed, stepBytes, checksum);
    }

    private static void RunOps(double seconds)
    {
        const int Len = 64, BitsLen = 512, Batch = 1024;
        double[] da = new double[Len], db = new double[Len], dc = new double[Len], dd = new double[Len], dt = new double[Len];
        float[] fa = new float[Len], fb = new float[Len], fc = new float[Len], fd = new float[Len], ft = new float[Len];
        int[] ia = new int[Len], ib = new int[Len], ic = new int[Len];
        uint[] ua = new uint[Len], ub = new uint[Len], uc = new uint[Len];
        short[] sa = new short[Len], sb = new short[Len], sc = new short[Len];
        byte[] ba = new byte[Len], bb = new byte[Len], bc = new byte[Len];
        long[] la = new long[Len], lb = new long[Len], lc = new long[Len];
        ulong[] bitsA = new ulong[8], bitsB = new ulong[8], bitsC = new ulong[8];

        var init = new Rng(1);
        RealOperators.RandomUniform<double>(da, -5.0, 5.0, ref init);
        RealOperators.RandomUniform<double>(db, -5.0, 5.0, ref init);
        RealOperators.RandomUniform<double>(dc, -5.0, 5.0, ref init);
        RealOperators.RandomUniform<double>(dd, -5.0, 5.0, ref init);
        RealOperators.RandomUniform<float>(fa, -5f, 5f, ref init);
        RealOperators.RandomUniform<float>(fb, -5f, 5f, ref init);
        RealOperators.RandomUniform<float>(fc, -5f, 5f, ref init);
        RealOperators.RandomUniform<float>(fd, -5f, 5f, ref init);
        IntegerOperators.RandomUniform<int>(ia, -1000, 1000, ref init);
        IntegerOperators.RandomUniform<int>(ib, -1000, 1000, ref init);
        IntegerOperators.RandomUniform<uint>(ua, 0u, 2000u, ref init);
        IntegerOperators.RandomUniform<uint>(ub, 0u, 2000u, ref init);
        IntegerOperators.RandomUniform<short>(sa, -500, 500, ref init);
        IntegerOperators.RandomUniform<short>(sb, -500, 500, ref init);
        IntegerOperators.RandomUniform<byte>(ba, 10, 200, ref init);
        IntegerOperators.RandomUniform<byte>(bb, 10, 200, ref init);
        IntegerOperators.RandomUniform<long>(la, -10000, 10000, ref init);
        IntegerOperators.RandomUniform<long>(lb, -10000, 10000, ref init);
        BitOperators.Randomize(bitsA, 0, BitsLen, ref init);
        BitOperators.Randomize(bitsB, 0, BitsLen, ref init);

        double perOpSeconds = Math.Max(0.25, seconds / 10.0);
        Measure("Real.RandomUniform<double>(64)", perOpSeconds, ref init, (ref Rng r) => RealOperators.RandomUniform<double>(dt, -5.0, 5.0, ref r));
        Measure("Real.RandomUniform<float>(64)", perOpSeconds, ref init, (ref Rng r) => RealOperators.RandomUniform<float>(ft, -5f, 5f, ref r));
        Measure("Real.Blend<double>(64)", perOpSeconds, ref init, (ref Rng r) => RealOperators.Blend<double>(da, db, dt, -5.0, 5.0, 0.5, ref r));
        Measure("Real.Blend<float>(64)", perOpSeconds, ref init, (ref Rng r) => RealOperators.Blend<float>(fa, fb, ft, -5f, 5f, 0.5f, ref r));
        Measure("Real.Arithmetic<double>(64)", perOpSeconds, ref init, (ref Rng r) => RealOperators.Arithmetic<double>(da, db, dt, ref r));
        Measure("Real.Sbx<double>(64)", perOpSeconds, ref init, (ref Rng r) => RealOperators.Sbx<double>(da, db, dt, -5.0, 5.0, 15.0, ref r));
        Measure("Real.Sbx<float>(64)", perOpSeconds, ref init, (ref Rng r) => RealOperators.Sbx<float>(fa, fb, ft, -5f, 5f, 15f, ref r));
        Measure("Real.DiffTrial<double>(64)", perOpSeconds, ref init, (ref Rng r) => RealOperators.DifferentialTrial<double>(da, db, dc, dd, dt, -5.0, 5.0, 0.5f, 0.7f, true, 3, ref r));
        Measure("Real.DiffTrial<float>(64)", perOpSeconds, ref init, (ref Rng r) => RealOperators.DifferentialTrial<float>(fa, fb, fc, fd, ft, -5f, 5f, 0.5f, 0.7f, true, 3, ref r));
        Measure("Int.RandomUniform<int>(64)", perOpSeconds, ref init, (ref Rng r) => IntegerOperators.RandomUniform<int>(ic, -1000, 1000, ref r));
        Measure("Int.RandomUniform<int>(64,full)", perOpSeconds, ref init, (ref Rng r) => IntegerOperators.RandomUniform<int>(ic, int.MinValue, int.MaxValue, ref r));
        Measure("Int.RandomUniform<short>(64)", perOpSeconds, ref init, (ref Rng r) => IntegerOperators.RandomUniform<short>(sc, -500, 500, ref r));
        Measure("Int.RandomUniform<byte>(64)", perOpSeconds, ref init, (ref Rng r) => IntegerOperators.RandomUniform<byte>(bc, 10, 200, ref r));
        Measure("Int.RandomUniform<long>(64,full)", perOpSeconds, ref init, (ref Rng r) => IntegerOperators.RandomUniform<long>(lc, long.MinValue, long.MaxValue, ref r));
        Measure("Int.Arithmetic<int>(64)", perOpSeconds, ref init, (ref Rng r) => IntegerOperators.Arithmetic<int>(ia, ib, ic, ref r));
        Measure("Int.Arithmetic<uint>(64)", perOpSeconds, ref init, (ref Rng r) => IntegerOperators.Arithmetic<uint>(ua, ub, uc, ref r));
        Measure("Int.Arithmetic<short>(64)", perOpSeconds, ref init, (ref Rng r) => IntegerOperators.Arithmetic<short>(sa, sb, sc, ref r));
        Measure("Int.Arithmetic<byte>(64)", perOpSeconds, ref init, (ref Rng r) => IntegerOperators.Arithmetic<byte>(ba, bb, bc, ref r));
        Measure("Int.Creep<int>(64, 0.25)", perOpSeconds, ref init, (ref Rng r) => IntegerOperators.Creep<int>(ic, -1000, 1000, 5, 0.25f, ref r));
        Measure("Bit.Randomize(512)", perOpSeconds, ref init, (ref Rng r) => BitOperators.Randomize(bitsC, 0, BitsLen, ref r));
        Measure("Bit.Uniform(512)", perOpSeconds, ref init, (ref Rng r) => BitOperators.Uniform(bitsA, bitsB, bitsC, 0, BitsLen, ref r));
        Measure("Bit.Binomial(512, 0.5)", perOpSeconds, ref init, (ref Rng r) => BitOperators.Binomial(bitsA, bitsB, bitsC, 0, BitsLen, 0.5f, 3, ref r));
        Measure("Bit.Binomial(512, 0.7)", perOpSeconds, ref init, (ref Rng r) => BitOperators.Binomial(bitsA, bitsB, bitsC, 0, BitsLen, 0.7f, 3, ref r));
        Measure("Bit.Flip(512, 0.5)", perOpSeconds, ref init, (ref Rng r) => BitOperators.Flip(bitsC, 0, BitsLen, 0.5f, ref r));
        Measure("Bit.Flip(512, 0.3)", perOpSeconds, ref init, (ref Rng r) => BitOperators.Flip(bitsC, 0, BitsLen, 0.3f, ref r));
        return;

        static void Measure(string label, double sec, ref Rng rng, RngAction action)
        {
            var r = rng;
            for (int i = 0; i < Batch * 4; i++) action(ref r);
            long calls = 0;
            var sw = Stopwatch.StartNew();
            do
            {
                for (int i = 0; i < Batch; i++) action(ref r);
                calls += Batch;
            } while (sw.Elapsed.TotalSeconds < sec);
            rng = r;
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{label,-34} {sw.Elapsed.TotalNanoseconds / calls,8:F1} ns/op"));
        }
    }

    private delegate void RngAction(ref Rng rng);

    private static void Loop<TGenome>(Func<GeneticAlgorithm<TGenome>> create, int gens, double seconds)
        where TGenome : IGenome<TGenome>, allows ref struct
    {
        Rounds(create, gens, WarmupSeconds);
        var (individuals, elapsed, stepBytes, checksum) = Rounds(create, gens, seconds);
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{elapsed.TotalNanoseconds / individuals:F1} ns/individual (wall), {stepBytes} B allocated while stepping, checksum {checksum:X16}"));
    }

    /// <summary>Runs whole rounds for at least <paramref name="seconds"/>; only the generations are timed, not construction.</summary>
    private static (long Individuals, TimeSpan Elapsed, long StepBytes, ulong Checksum) Rounds<TGenome>(
        Func<GeneticAlgorithm<TGenome>> create, int gens, double seconds)
        where TGenome : IGenome<TGenome>, allows ref struct
    {
        long individuals = 0, stepBytes = 0;
        var elapsed = TimeSpan.Zero;
        ulong checksum;
        var total = Stopwatch.StartNew();
        do
        {
            var ga = create();
            long bytes = GC.GetTotalAllocatedBytes(precise: true);
            long start = Stopwatch.GetTimestamp();
            ga.Run(gens);
            elapsed += Stopwatch.GetElapsedTime(start);
            stepBytes += GC.GetTotalAllocatedBytes(precise: true) - bytes;
            individuals += (long)gens * ga.PopulationSize;

            checksum = 14695981039346656037UL; // FNV-1a over the score bits
            foreach (double score in ga.Scores)
                checksum = (checksum ^ BitConverter.DoubleToUInt64Bits(score)) * 1099511628211UL;
        } while (total.Elapsed.TotalSeconds < seconds);
        return (individuals, elapsed, stepBytes, checksum);
    }
}
