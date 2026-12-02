using System.Diagnostics;
using GA;
using GA.Samples;

bool stressOnly = args.Contains("--stress");
double stressSeconds = 5.0;
for (int i = 0; i < args.Length - 1; i++)
{
    if (args[i] == "--seconds" && double.TryParse(args[i + 1], System.Globalization.CultureInfo.InvariantCulture, out double s) && s > 0)
        stressSeconds = s;
}

if (stressOnly)
{
    SplatStressTest.RunAll(stressSeconds);
    return;
}

// No options passed: SampleGenome.RecommendedOptions (derived from its 64 variables) are used.
Run("Spread 32 points (maximize min distance)", () =>
{
    var ga = GeneticAlgorithm.Create<SampleGenome>(o => o with { Seed = 1, MaxGenerations = 500 });
    Describe(ga.Options);
    ga.Run();
    Console.WriteLine($"  best min distance = {ga.BestFitness:F4} after {ga.Generation} generations");
});

Run("Rastrigin, 20 dimensions (minimize)", () =>
{
    var ga = GeneticAlgorithm.Create<Rastrigin>(o => o with { Seed = 2 });
    Describe(ga.Options);
    ga.Run(stop: g => g.BestFitness < 1e-3);
    Console.WriteLine($"  best value = {ga.BestFitness:F5} after {ga.Generation} generations");
});

// CurveProblem's [Options] method adjusts CurveFit.RecommendedOptions.
Run("Curve fit with a [Problem] class (minimize MSE)", () =>
{
    var problem = CurveProblem.FromCubic(0.5f, -1.25f, 2f, 3.3f);
    var ga = new GeneticAlgorithm<CurveFit>(problem, o => o with { Seed = 3 });
    Describe(ga.Options);
    ga.Run(stop: g => g.BestFitness < 1e-5);
    Console.WriteLine($"  MSE = {ga.BestFitness:E3} after {ga.Generation} generations");
    Console.WriteLine($"  {ga.Best.ToString()}");
});

Run("Backpack, 40 kg (maximize value; optimum is 164)", () =>
{
    var ga = new GeneticAlgorithm<BackpackGenome>(new BackpackProblem(), o => o with { Seed = 4 });
    Describe(ga.Options);
    ga.Run(stop: g => g.BestIsFeasible && g.BestFitness >= 164);
    Console.WriteLine($"  best value = {ga.BestFitness} after {ga.Generation} generations");
    Console.WriteLine(BackpackProblem.Describe(ga.Best));
});

// [Constraint] only: two constraints in different units, each scaled to a fraction of its limit.
Run("Tin can, 1 L on an 8 cm shelf (minimize area; optimum ≈ 567.07 cm²)", () =>
{
    var ga = new GeneticAlgorithm<TinCan>(new TinCanProblem(), o => o with { Seed = 5 });
    Describe(ga.Options);
    ga.Run();
    var can = ga.Best;
    Console.WriteLine($"  area = {ga.BestFitness:F2} cm² after {ga.Generation} generations, feasible: {ga.BestIsFeasible}");
    Console.WriteLine($"  r = {can.Radius:F3} cm, h = {can.Height:F3} cm, volume = {can.Volume:F1} cm³");
});

// [Repair] only: an equality constraint (exactly 10 per team) enforced by construction.
Run("Team split, 2 × 10 players (minimize skill gap; optimum is 1)", () =>
{
    var problem = new TeamSplitProblem();
    var ga = new GeneticAlgorithm<TeamSplit>(problem, o => o with { Seed = 3 });
    Describe(ga.Options);
    ga.Run(stop: g => g.BestFitness <= 1);
    Console.WriteLine($"  gap = {ga.BestFitness} after {ga.Generation} generations");
    Console.WriteLine(problem.Describe(ga.Best));
});

// [PermutationGene]: a tour is always a valid permutation, whatever the operators do to it.
Run("Travelling salesman, 30 cities on a circle (minimize tour length; optimum is 6.2717)", () =>
{
    var problem = new TspProblem(Tour.Cities, seed: 7);
    var ga = new GeneticAlgorithm<Tour>(problem, o => o with { Seed = 6 });
    Describe(ga.Options);
    ga.Run(stop: g => g.BestFitness <= problem.Optimum * 1.0001);
    Console.WriteLine($"  tour length = {ga.BestFitness:F4} (optimum {problem.Optimum:F4}) after {ga.Generation} generations");
    Console.WriteLine($"  {ga.Best.ToString()}");
});

SplatStressTest.RunAll(stressSeconds);

static void Describe(GaOptions o) => Console.WriteLine(
    $"  options: population {o.PopulationSize}, max {o.MaxGenerations} generations, mutation {o.MutationRate:G3}, " +
    $"elite {o.EliteCount}, {o.Selection}");

static void Run(string title, Action body)
{
    Console.WriteLine(title);
    var sw = Stopwatch.StartNew();
    body();
    Console.WriteLine($"  ({sw.ElapsedMilliseconds} ms)\n");
}
