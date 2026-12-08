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

// Ctrl+C ends the current run and prints its best so far; the remaining samples are skipped.
using var cts = new CancellationTokenSource();
ConsoleCancelEventHandler onCancel = (_, e) => { e.Cancel = true; cts.Cancel(); };
Console.CancelKeyPress += onCancel;

// No options passed: SampleGenome.RecommendedOptions (derived from its 64 variables) are used.
Run("Spread 32 points (maximize min distance)", () =>
{
    var ga = GeneticAlgorithm.Create<SampleGenome>(o => o with { Seed = 1, MaxGenerations = 500 });
    Describe(ga.Options);
    ga.Run(cts.Token);
    Console.WriteLine($"  best min distance = {ga.BestFitness:F4} after {ga.Generation} generations");
});

Run("Rastrigin, 20 dimensions (minimize)", () =>
{
    var ga = GeneticAlgorithm.Create<Rastrigin>(o => o with { Seed = 2 });
    Describe(ga.Options);
    ga.Run(stop: g => g.BestFitness < 1e-3, cts.Token);
    Console.WriteLine($"  best value = {ga.BestFitness:F5} after {ga.Generation} generations");
});

// CurveProblem's [Options] method adjusts CurveFit.RecommendedOptions.
Run("Curve fit with a [Problem] class (minimize MSE)", () =>
{
    var problem = CurveProblem.FromCubic(0.5f, -1.25f, 2f, 3.3f);
    var ga = new GeneticAlgorithm<CurveFit>(problem, o => o with { Seed = 3 });
    Describe(ga.Options);
    ga.Run(stop: g => g.BestFitness < 1e-5, cts.Token);
    Console.WriteLine($"  MSE = {ga.BestFitness:E3} after {ga.Generation} generations");
    Console.WriteLine($"  {ga.Best.ToString()}");
});

Run("Backpack, 40 kg (maximize value; optimum is 164)", () =>
{
    var ga = new GeneticAlgorithm<BackpackGenome>(new BackpackProblem(), o => o with { Seed = 4 });
    Describe(ga.Options);
    ga.Run(stop: g => g.BestIsFeasible && g.BestFitness >= 164, cts.Token);
    Console.WriteLine($"  best value = {ga.BestFitness} after {ga.Generation} generations");
    Console.WriteLine(BackpackProblem.Describe(ga.Best));
});

// [Constraint] only: two constraints in different units, each scaled to a fraction of its limit.
Run("Tin can, 1 L on an 8 cm shelf (minimize area; optimum ≈ 567.07 cm²)", () =>
{
    var ga = new GeneticAlgorithm<TinCan>(new TinCanProblem(), o => o with { Seed = 5 });
    Describe(ga.Options);
    ga.Run(cts.Token);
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
    ga.Run(stop: g => g.BestFitness <= 1, cts.Token);
    Console.WriteLine($"  gap = {ga.BestFitness} after {ga.Generation} generations");
    Console.WriteLine(problem.Describe(ga.Best));
});

// [Permutation]: a tour is always a valid permutation, whatever the operators do to it.
Run("Travelling salesman, 30 cities on a circle (minimize tour length; optimum is 6.2717)", () =>
{
    var problem = new TspProblem(Tour.Cities, seed: 7);
    var ga = new GeneticAlgorithm<Tour>(problem, o => o with { Seed = 6 });
    Describe(ga.Options);
    ga.Run(stop: g => g.BestFitness <= problem.Optimum * 1.0001, cts.Token);
    Console.WriteLine($"  tour length = {ga.BestFitness:F4} (optimum {problem.Optimum:F4}) after {ga.Generation} generations");
    Console.WriteLine($"  {ga.Best.ToString()}");
});

// Nested genomes: a Car contains an Engine and four Wheels, each with its own genes; their operators run inside the car's.
Run("Car with an engine and four wheels (minimize distance from the target; optimum is 0)", () =>
{
    var ga = new GeneticAlgorithm<Car>(new CarProblem(), o => o with { Seed = 8 });
    Describe(ga.Options);
    ga.Run(stop: g => g.BestFitness < 1e-3, cts.Token);
    var car = ga.Best;
    Console.WriteLine($"  distance = {ga.BestFitness:E2} after {ga.Generation} generations");
    Console.WriteLine($"  {car.ToString()}");
});

// Gene.Runtime: one tour genome, sized per problem by its [Shape] method; both sizes could run side by side.
foreach (int cities in new[] { 20, 50 })
{
    Run($"Travelling salesman, {cities} cities sized at run time (minimize tour length)", () =>
    {
        var problem = new CircleTspProblem(cities, seed: 7);
        var ga = new GeneticAlgorithm<AnyTour>(problem, o => o with { Seed = 9 });
        Describe(ga.Options);
        ga.Run(stop: g => g.BestFitness <= problem.Optimum * 1.0001, cts.Token);
        Console.WriteLine($"  tour length = {ga.BestFitness:F4} (optimum {problem.Optimum:F4}) after {ga.Generation} generations, " +
                          $"record {ga.Shape!.RecordSize} bytes");
    });
}

// A self-evaluating genome takes its shape in GeneticAlgorithm.Create.
Run("Rastrigin, 10 dimensions chosen at run time (minimize)", () =>
{
    var ga = GeneticAlgorithm.Create<AnyRastrigin>(new AnyRastrigin.Shape(xLength: 10), o => o with { Seed = 10 });
    Describe(ga.Options);
    ga.Run(stop: g => g.BestFitness < 1e-3, cts.Token);
    Console.WriteLine($"  best value = {ga.BestFitness:F5} after {ga.Generation} generations");
});

// MaxLength = Gene.Runtime: a variable-length gene whose longest length depends on the input.
Run("Change for €12.89 in euro coins (minimize coins; optimum is 12)", () =>
{
    var problem = new ChangeProblem(1289);
    var ga = new GeneticAlgorithm<Change>(problem, o => o with { Seed = 11 });
    Describe(ga.Options);
    ga.Run(stop: g => g.BestFitness <= problem.Optimum, cts.Token);
    Console.WriteLine($"  coins = {ga.BestFitness} (optimum {problem.Optimum}) after {ga.Generation} generations");
    Console.WriteLine($"  {ChangeProblem.Describe(ga.Best)} cents");
});

Console.CancelKeyPress -= onCancel; // the stress test has no token: let Ctrl+C end the process
if (cts.IsCancellationRequested) return;
SplatStressTest.RunAll(stressSeconds);

static void Describe(GaOptions o) => Console.WriteLine(
    $"  options: population {o.PopulationSize}, max {o.MaxGenerations} generations, mutation {o.MutationRate}, " +
    $"elite {o.EliteCount}, {o.Selection}");

void Run(string title, Action body)
{
    if (cts.IsCancellationRequested) return;
    Console.WriteLine(title);
    var sw = Stopwatch.StartNew();
    body();
    Console.WriteLine($"  ({sw.ElapsedMilliseconds} ms)\n");
}
