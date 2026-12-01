using System.Diagnostics;
using GA;
using GA.Samples;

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
    ga.Run(stop: g => g.BestFitness < 1e-3f);
    Console.WriteLine($"  best value = {ga.BestFitness:F5} after {ga.Generation} generations");
});

// CurveProblem's [Options] method adjusts CurveFit.RecommendedOptions.
Run("Curve fit with a [Problem] class (minimize MSE)", () =>
{
    var problem = CurveProblem.FromCubic(0.5f, -1.25f, 2f, 3.3f);
    var ga = new GeneticAlgorithm<CurveFit>(problem, o => o with { Seed = 3 });
    Describe(ga.Options);
    ga.Run(stop: g => g.BestFitness < 1e-5f);
    Console.WriteLine($"  MSE = {ga.BestFitness:E3} after {ga.Generation} generations");
    Console.WriteLine($"  {ga.Best.ToString()}");
});

static void Describe(GaOptions o) => Console.WriteLine(
    $"  options: population {o.PopulationSize}, max {o.MaxGenerations} generations, mutation {o.MutationRate:G3}, " +
    $"elite {o.EliteCount}, tournament {o.TournamentSize}");

static void Run(string title, Action body)
{
    Console.WriteLine(title);
    var sw = Stopwatch.StartNew();
    body();
    Console.WriteLine($"  ({sw.ElapsedMilliseconds} ms)\n");
}
