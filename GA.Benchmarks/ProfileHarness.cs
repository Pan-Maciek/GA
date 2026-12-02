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
            default: throw new ArgumentException("Usage: profile mixed|wide|sbx|mutations|splat [--pop N] [--threads N] [--gens N] [--seconds S]");
        }
    }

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
