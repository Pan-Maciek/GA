using System.Diagnostics;
using Ga;
using Ga.Samples;

Run("Spread 32 points (maximize min distance)", () =>
{
    var ga = GeneticAlgorithm.Create<SampleGenome>(new GaOptions { PopulationSize = 400, Seed = 1 });
    ga.Run(500);
    Console.WriteLine($"  best min distance = {ga.BestFitness:F4} after {ga.Generation} generations");
});

Run("Rastrigin, 20 dimensions (minimize)", () =>
{
    var ga = GeneticAlgorithm.Create<Rastrigin>(new GaOptions { PopulationSize = 500, Seed = 2 });
    ga.Run(maxGenerations: 3000, stop: g => g.BestFitness < 1e-3f);
    Console.WriteLine($"  best value = {ga.BestFitness:F5} after {ga.Generation} generations");
});

Run("Curve fit with a [Problem] class (minimize MSE)", () =>
{
    var problem = CurveProblem.FromCubic(0.5f, -1.25f, 2f, 3.3f);
    var ga = new GeneticAlgorithm<CurveFit>(problem, new GaOptions { PopulationSize = 300, Seed = 3 });
    ga.Run(maxGenerations: 2000, stop: g => g.BestFitness < 1e-5f);
    Console.WriteLine($"  MSE = {ga.BestFitness:E3} after {ga.Generation} generations");
    Console.WriteLine($"  {ga.Best.ToString()}");
});

static void Run(string title, Action body)
{
    Console.WriteLine(title);
    var sw = Stopwatch.StartNew();
    body();
    Console.WriteLine($"  ({sw.ElapsedMilliseconds} ms)\n");
}
