using System.Globalization;

namespace GA.Benchmarks;

/// <summary>
/// How good the solutions are, not how fast the engine is. Budgets are fitness evaluations, so the results do not depend
/// on the machine or its load; one run reports its best at every budget. Every configuration gets the same seeds and the
/// same random instances, so they can be compared seed by seed.
/// </summary>
/// <remarks>
/// <code>
/// dotnet run -c Release --project GA.Benchmarks -- quality                       # generated defaults, all problems
/// dotnet run -c Release --project GA.Benchmarks -- quality population --problem real        # the real functions
/// dotnet run -c Release --project GA.Benchmarks -- quality population --problem tsp --seeds 20 --evals 3000000
/// </code>
/// Cells: median distance from the reference in percent (real functions: the median value itself), and in how many seeds the
/// configuration beat the first one, e.g. <c>3.1 (17)</c>.
/// </remarks>
public static class QualityHarness
{
    private static readonly long[] Budgets = [10_000, 30_000, 100_000, 300_000, 1_000_000, 3_000_000, 10_000_000];

    private sealed record Config(
        string Name,
        Func<GaOptions, GaOptions> Change,
        IslandOptions? Islands = null,
        Func<int, GaOptions, GaOptions>? PerIsland = null,
        DeOptions? De = null,
        CmaOptions? Cma = null);

    private static Config[] Set(string name) => name switch
    {
        "defaults" => [new("defaults", o => o)],
        "population" => [new("defaults", o => o), .. new[] { 50, 100, 200, 300, 500, 1000 }.Select(p =>
            new Config($"population {p}", o => WithPopulation(o, p))),
            // The generated defaults used tournament 2 below 200 individuals until 5 became the default everywhere.
            .. new[] { 50, 100 }.Select(p => new Config($"population {p}, tournament 2",
                o => WithPopulation(o, p) with { Selection = Selection.Tournament(2) }))],
        "pressure" => [new("defaults", o => o), .. from p in new[] { 50, 100, 200 } from t in new[] { 2, 3, 5 }
            select new Config($"population {p}, tournament {t}", o => WithPopulation(o, p) with { Selection = Selection.Tournament(t) })],
        "tournament" => [new("defaults", o => o), .. new[] { 3, 4, 5, 7, 10 }.Select(t =>
            new Config($"tournament {t}", o => o with { Selection = Selection.Tournament(t) }))],
        "rates" => [new("defaults", o => o),
            .. new[] { 0.1f, 0.2f, 0.4f }.Select(m => new Config($"mutation {m}", o => o with { MutationRate = Rate.Fixed(m) })),
            .. new[] { 0.5f, 0.75f }.Select(c => new Config($"crossover {c}", o => o with { CrossoverRate = c }))],
        "diversity" => [new("defaults", o => o),
            new("MutateDuplicates", o => o with { MutateDuplicates = true }),
            new("Stagnation(x1, x3, 50)", Stagnation),
            new("both", o => Stagnation(o) with { MutateDuplicates = true }),
            new("population 100", o => WithPopulation(o, 100)),
            new("population 100, MutateDuplicates", o => WithPopulation(o, 100) with { MutateDuplicates = true }),
            new("population 100, both", o => Stagnation(WithPopulation(o, 100)) with { MutateDuplicates = true })],
        "scale" => [new("defaults", o => o), .. new[] { 0.3f, 0.4f, 0.5f, 0.6f, 0.7f }.Select(f =>
            new Config($"mutation rate x{f}", o => Scale(o, f)))],
        "islands" => [
            new("defaults", o => o),
            new("4x(P/4) ring, every 25", o => WithPopulation(o, Math.Max(8, o.PopulationSize / 4)),
                new IslandOptions { Count = 4, MigrationInterval = 25, MigrantCount = 1, Topology = MigrationTopology.Ring }),
            new("4x(P/4) ring, every 50", o => WithPopulation(o, Math.Max(8, o.PopulationSize / 4)),
                new IslandOptions { Count = 4, MigrationInterval = 50, MigrantCount = 1, Topology = MigrationTopology.Ring }),
            new("4x(P/4) bidir, every 25", o => WithPopulation(o, Math.Max(8, o.PopulationSize / 4)),
                new IslandOptions { Count = 4, MigrationInterval = 25, MigrantCount = 1, Topology = MigrationTopology.BidirectionalRing }),
            new("4x(P/4) random, every 25", o => WithPopulation(o, Math.Max(8, o.PopulationSize / 4)),
                new IslandOptions { Count = 4, MigrationInterval = 25, MigrantCount = 1, Topology = MigrationTopology.Random }),
            new("4x(P/4) all-to-all, every 25", o => WithPopulation(o, Math.Max(8, o.PopulationSize / 4)),
                new IslandOptions { Count = 4, MigrationInterval = 25, MigrantCount = 1, Topology = MigrationTopology.AllToAll }),
            new("8x(P/8) ring, every 25", o => WithPopulation(o, Math.Max(8, o.PopulationSize / 8)),
                new IslandOptions { Count = 8, MigrationInterval = 25, MigrantCount = 1, Topology = MigrationTopology.Ring }),
            new("4x(P/4) hetero ring, every 25", o => o,
                new IslandOptions { Count = 4, MigrationInterval = 25, MigrantCount = 1, Topology = MigrationTopology.Ring },
                HeterogeneousIsland),
            new("4x(P/2) ring, every 25", o => WithPopulation(o, Math.Max(8, o.PopulationSize / 2)),
                new IslandOptions { Count = 4, MigrationInterval = 25, MigrantCount = 1, Topology = MigrationTopology.Ring }),
        ],
        "de" => [
            new("defaults (GA)", o => o),
            new("DE SHADE (default pop)", o => o, De: new DeOptions()),
            new("DE SHADE (pop 100)", o => o, De: new DeOptions { PopulationSize = 100 }),
            new("DE L-SHADE (100->12)", o => o, De: new DeOptions { PopulationSize = 100, MinPopulationSize = 12 }),
            new("DE L-SHADE (180->12)", o => o, De: new DeOptions { PopulationSize = 180, MinPopulationSize = 12 }),
            new("DE SHADE (pop 50)", o => o, De: new DeOptions { PopulationSize = 50 }),
            new("DE/cur-to-best/1 SHADE (100)", o => o, De: new DeOptions { PopulationSize = 100, Strategy = DeStrategy.CurrentToBest1 }),
            new("DE/rand/1 (F=0.5, CR=0.9, 100)", o => o, De: new DeOptions { PopulationSize = 100, Strategy = DeStrategy.Rand1, ScaleFactor = 0.5f, CrossoverRate = 0.9f, ArchiveSize = 0 }),
            new("DE/best/1 (F=0.5, CR=0.9, 100)", o => o, De: new DeOptions { PopulationSize = 100, Strategy = DeStrategy.Best1, ScaleFactor = 0.5f, CrossoverRate = 0.9f, ArchiveSize = 0 }),
        ],
        "cma" => [ // only genomes made of real numbers: use --problem real
            new("defaults (GA)", o => o),
            new("DE SHADE", o => o, De: new DeOptions()),
            new("CMA-ES", o => o, Cma: new CmaOptions()),
            new("CMA-ES, no restarts", o => o, Cma: new CmaOptions { Restart = false }),
            new("CMA-ES, population 50", o => o, Cma: new CmaOptions { PopulationSize = 50 })],
        "replacement" => [new("defaults", o => o),
            new("MutateDuplicates", o => o with { MutateDuplicates = true }),
            new("Plus()", o => o with { Replacement = Replacement.Plus() }),
            .. new[] { 50, 10, 1 }.Select(c => new Config($"Plus({c})", o => o with { Replacement = Replacement.Plus(c) })),
            new("Plus(), MutateDuplicates", o => o with { Replacement = Replacement.Plus(), MutateDuplicates = true }),
            new("Plus(10), MutateDuplicates", o => o with { Replacement = Replacement.Plus(10), MutateDuplicates = true }),
            new("Plus(10), tournament 2", o => o with { Replacement = Replacement.Plus(10), Selection = Selection.Tournament(2) })],
        _ => throw new ArgumentException("Usage: quality [defaults|population|pressure|tournament|rates|scale|diversity|islands|de|cma|replacement] [--problem NAME] [--seeds N] [--evals N] [--threads N]"),
    };

    /// <summary>Only the population changes; the elite stays 1% of it, as in the generated defaults. The tournament size stays.</summary>
    private static GaOptions WithPopulation(GaOptions o, int population) => o with { PopulationSize = population, EliteCount = Math.Max(1, population / 100) };

    /// <summary>The generated mutation rate times <paramref name="factor"/>.</summary>
    private static GaOptions Scale(GaOptions o, float factor) =>
        o with { MutationRate = Rate.Fixed(Math.Min(1f, factor * o.MutationRate!.Get(new RateContext(0, o.MaxGenerations, 0, 1)))) };

    private static GaOptions Stagnation(GaOptions o)
    {
        float normal = o.MutationRate!.Get(new RateContext(0, o.MaxGenerations, 0, 1));
        return o with { MutationRate = Rate.Stagnation(normal, Math.Min(1, normal * 3), after: 50) };
    }

    private static GaOptions HeterogeneousIsland(int index, GaOptions o)
    {
        float[] scales = [0.5f, 1.0f, 1.5f, 2.5f];
        int[] tournaments = [7, 5, 3, 2];
        int slot = index % scales.Length;
        return Scale(WithPopulation(o, Math.Max(8, o.PopulationSize / 4)), scales[slot]) with
        {
            Selection = Selection.Tournament(tournaments[slot]),
        };
    }

    public static void Run(string[] args)
    {
        string set = args.Length > 0 && !args[0].StartsWith("--") ? args[0] : "defaults";
        string filter = "";
        int seeds = 20, threads = Math.Max(1, Environment.ProcessorCount / 2);
        long evals = 1_000_000;
        for (int i = args.Length > 0 && !args[0].StartsWith("--") ? 1 : 0; i + 1 < args.Length; i += 2)
        {
            string value = args[i + 1];
            switch (args[i])
            {
                case "--problem": filter = value; break;
                case "--seeds": seeds = int.Parse(value, CultureInfo.InvariantCulture); break;
                case "--evals": evals = long.Parse(value, CultureInfo.InvariantCulture); break;
                case "--threads": threads = int.Parse(value, CultureInfo.InvariantCulture); break;
                default: throw new ArgumentException($"Unknown option {args[i]}.");
            }
        }
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        var configs = Set(set);
        var budgets = Budgets.Where(b => b <= evals).ToArray();

        void Tsp<TTour>(int cities, string operators = "") where TTour : IGenome<TTour>, allows ref struct
        {
            if (!$"tsp{cities}".Contains(filter)) return;
            var problems = new RandomTsp[seeds];
            Parallel.For(0, seeds, new ParallelOptions { MaxDegreeOfParallelism = threads }, s => problems[s] = new RandomTsp(cities, s));
            Compare<TTour>($"tsp{cities}{operators}", "% above the reference tour", configs, budgets, seeds, threads,
                s => (IProblem<TTour>)(object)problems[s], (s, best) => 100 * (best / problems[s].Reference - 1));
        }
        Tsp<Tour20>(20);
        Tsp<Tour50>(50);
        Tsp<Tour100>(100);
        Tsp<TourErx>(100, ", inversion and ERX");
        Tsp<TourPos>(100, ", inversion and POS");
        Tsp<TourAp>(100, ", inversion and AP");
        Tsp<TourDisplacement>(100, ", displacement and OX");
        Tsp<TourOrOpt>(100, ", Or-opt and OX");
        Tsp<TourOrOptErx>(100, ", Or-opt and ERX");
        Tsp<TourMix>(100, ", inversion or Or-opt, and OX");
        Tsp<TourMixErx>(100, ", inversion or Or-opt, and ERX");
        Tsp<TourDisplacementErx>(100, ", displacement and ERX");
        Tsp<Tour200>(200);
        if ("assignment60".Contains(filter))
        {
            var problems = new RandomAssignment[seeds];
            Parallel.For(0, seeds, new ParallelOptions { MaxDegreeOfParallelism = threads }, s => problems[s] = new RandomAssignment(s));
            void Assign<T>(string operators) where T : IGenome<T>, allows ref struct =>
                Compare<T>($"assignment60, {operators}", "% above the reference cost", configs, budgets, seeds, threads,
                    s => (IProblem<T>)(object)problems[s], (s, best) => 100 * (best / problems[s].Reference - 1));
            Assign<Assignment60>("inversion and OX (default)");
            Assign<AssignmentInversionCx>("inversion and CX");
            Assign<AssignmentSwapOx>("swap and OX");
            Assign<AssignmentSwapPmx>("swap and PMX");
            Assign<AssignmentSwapCx>("swap and CX");
            Assign<AssignmentSwapPos>("swap and POS");
            Assign<AssignmentSwapAp>("swap and AP");
        }

        void Pack<TPack>(int items) where TPack : IGenome<TPack>, allows ref struct
        {
            if (!$"knapsack{items}".Contains(filter)) return;
            var problems = Enumerable.Range(0, seeds).Select(s => new Knapsack(items, s)).ToArray();
            Compare<TPack>($"knapsack{items}", "% below the optimum", configs, budgets, seeds, threads,
                s => (IProblem<TPack>)(object)problems[s], (s, best) => 100 * (1 - best / problems[s].Optimum));
        }
        Pack<Pack100>(100);
        Pack<Pack500>(500);

        void Real<TReal>(Landscape landscape, int dimensions, string operators = "") where TReal : IGenome<TReal>, allows ref struct
        {
            string name = $"{landscape}{dimensions}".ToLowerInvariant();
            if (!name.Contains(filter) && filter != "real") return;
            Compare<TReal>(name + operators, "value, optimum 0", configs, budgets, seeds, threads,
                s => (IProblem<TReal>)(object)new RealFunction(landscape, dimensions, s), (_, best) => best);
        }
        void Float<TReal>(Landscape landscape, int dimensions) where TReal : IGenome<TReal>, allows ref struct
        {
            string name = $"float{landscape}{dimensions}".ToLowerInvariant();
            if (!name.Contains(filter)) return;
            Compare<TReal>(name, "value, optimum 0", configs, budgets, seeds, threads,
                s => (IProblem<TReal>)(object)new RealFunction(landscape, dimensions, s), (_, best) => best);
        }
        foreach (var landscape in Enum.GetValues<Landscape>())
        {
            Float<Float4>(landscape, 4);
            Float<Float5>(landscape, 5);
            Float<Float6>(landscape, 6);
            Float<Float7>(landscape, 7);
            Real<Real10>(landscape, 10);
            Real<Real20>(landscape, 20);
            Real<Real50>(landscape, 50);
            Real<Real50Polynomial>(landscape, 50, ", polynomial and BLX");
            Real<Real50Sbx>(landscape, 50, ", Gaussian and SBX");
            Real<Real50SbxPolynomial>(landscape, 50, ", polynomial and SBX");
        }
    }

    private static void Compare<TGenome>(string name, string unit, Config[] configs, long[] budgets, int seeds, int threads,
        Func<int, IProblem<TGenome>> problem, Func<int, double, double> gap)
        where TGenome : IGenome<TGenome>, allows ref struct
    {
        var gaps = new double[configs.Length, seeds, budgets.Length];
        Parallel.For(0, configs.Length * seeds, new ParallelOptions { MaxDegreeOfParallelism = threads }, k =>
        {
            int c = k / seeds, s = k % seeds;
            var cfg = configs[c];
            if (cfg.De is DeOptions deOpts)
            {
                var opts = deOpts with
                {
                    Seed = (ulong)s,
                    Parallel = false,
                    MaxEvaluations = deOpts.MinPopulationSize is not null ? budgets[^1] : deOpts.MaxEvaluations,
                };
                var de = new DifferentialEvolution<TGenome>(problem(s), opts);
                for (int b = 0; b < budgets.Length; b++)
                {
                    while (de.Evaluations + de.PopulationSize <= budgets[b]) de.Step();
                    gaps[c, s, b] = de.BestIsFeasible ? gap(s, de.BestFitness) : double.PositiveInfinity;
                }
            }
            else if (cfg.Cma is CmaOptions cmaOpts)
            {
                CmaRun<TGenome> run = CmaRuns.Of<TGenome>() ?? throw new ArgumentException($"CMA-ES cannot run {name}: use --problem real.");
                run(problem(s), cmaOpts with { Seed = (ulong)s, Parallel = false }, budgets, (b, best) => gaps[c, s, b] = gap(s, best));
            }
            else if (cfg.Islands is IslandOptions islandOpts)
            {
                var model = new IslandModel<TGenome>(
                    problem(s),
                    islandOpts with { Seed = (ulong)s, Parallel = false },
                    (i, o) => cfg.PerIsland is not null ? cfg.PerIsland(i, o) : cfg.Change(o));
                int children = 0;
                foreach (var isl in model.Islands) children += isl.PopulationSize - isl.Options.EliteCount;
                long used = model.TotalPopulationSize;
                for (int b = 0; b < budgets.Length; b++)
                {
                    for (; used + children <= budgets[b]; used += children) model.Step();
                    gaps[c, s, b] = model.BestIsFeasible ? gap(s, model.BestFitness) : double.PositiveInfinity;
                }
            }
            else
            {
                GaOptions Configure(GaOptions o) => cfg.Change(o) with { Seed = (ulong)s, Parallel = false };
                var ga = new GeneticAlgorithm<TGenome>(problem(s), Configure);
                int children = ga.ChildrenPerGeneration;
                long used = ga.PopulationSize;
                for (int b = 0; b < budgets.Length; b++)
                {
                    // Stops before the budget is exceeded, so larger populations get no extra evaluations.
                    for (; used + children <= budgets[b]; used += children) ga.Step();
                    // An infeasible best is worth nothing, whatever its fitness.
                    gaps[c, s, b] = ga.BestIsFeasible ? gap(s, ga.BestFitness) : double.PositiveInfinity;
                }
            }
        });

        Console.WriteLine($"\n{name}: {unit}; median of {seeds} seeds (seeds better than '{configs[0].Name}')");
        Console.WriteLine($"{"evaluations",-34}{string.Concat(budgets.Select(b => $"{b,14:N0}"))}");
        for (int c = 0; c < configs.Length; c++)
        {
            Console.Write($"{configs[c].Name,-34}");
            for (int b = 0; b < budgets.Length; b++)
            {
                var sorted = Enumerable.Range(0, seeds).Select(s => gaps[c, s, b]).Order().ToArray();
                double median = (sorted[(seeds - 1) / 2] + sorted[seeds / 2]) / 2;
                int better = Enumerable.Range(0, seeds).Count(s => gaps[c, s, b] < gaps[0, s, b] - 1e-9);
                Console.Write($"{(c == 0 ? Format(median) : $"{Format(median)} ({better})"),14}");
            }
            Console.WriteLine();
        }
    }

    private static string Format(double value) => value is < 0.01 and > 1e-12 ? value.ToString("0.0e0") : value.ToString("F2");
}

/// <summary>One CMA-ES run that reports its best at every budget.</summary>
internal delegate void CmaRun<TGenome>(IProblem<TGenome> problem, CmaOptions options, long[] budgets, Action<int, double> report)
    where TGenome : IGenome<TGenome>, allows ref struct;

/// <summary>CMA-ES only accepts genomes of reals at compile time, but the harness is generic over all genomes.</summary>
internal static class CmaRuns
{
    private static void Run<TGenome>(IProblem<TGenome> problem, CmaOptions options, long[] budgets, Action<int, double> report)
        where TGenome : IRealGenome<TGenome>, allows ref struct
    {
        var cma = new CmaEs<TGenome>(problem, options);
        for (int b = 0; b < budgets.Length; b++)
        {
            while (cma.Evaluations + cma.NextPopulationSize <= budgets[b]) cma.Step();
            report(b, cma.BestFitness);
        }
    }

    public static CmaRun<TGenome>? Of<TGenome>() where TGenome : IGenome<TGenome>, allows ref struct =>
        new Delegate[]
        {
            (CmaRun<Real10>)Run, (CmaRun<Real20>)Run, (CmaRun<Real50>)Run, (CmaRun<Real50Polynomial>)Run, (CmaRun<Real50Sbx>)Run,
            (CmaRun<Real50SbxPolynomial>)Run, (CmaRun<Float4>)Run, (CmaRun<Float5>)Run, (CmaRun<Float6>)Run, (CmaRun<Float7>)Run,
        }.OfType<CmaRun<TGenome>>().FirstOrDefault();
}
