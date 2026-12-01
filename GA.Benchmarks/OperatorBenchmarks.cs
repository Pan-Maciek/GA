using BenchmarkDotNet.Attributes;
using GA;

namespace GA.Benchmarks;

/// <summary>
/// Each building block of a generation, run once over a whole population, single-threaded. Splits the
/// numbers from <see cref="EngineBenchmarks"/> into operators, memory traffic and evaluation.
/// </summary>
[MemoryDiagnoser]
public class OperatorBenchmarks
{
    private PopulationStorage _a = null!;
    private PopulationStorage _b = null!;
    private double[] _scores = null!;
    private IProblem<Mixed> _problem = null!;
    private float _rate;

    [Params(4096, 65536)]
    public int PopulationSize { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _a = new PopulationStorage(Mixed.Layout, PopulationSize);
        _b = new PopulationStorage(Mixed.Layout, PopulationSize);
        _scores = new double[PopulationSize];
        _problem = Mixed.DefaultProblem;
        _rate = 1f / Mixed.Layout.GeneCount;
        var rng = new Rng(1);
        for (int i = 0; i < PopulationSize; i++)
        {
            Mixed.Randomize(_a.View<Mixed>(i), ref rng);
            Mixed.Randomize(_b.View<Mixed>(i), ref rng);
        }
    }

    [Benchmark]
    public void Randomize()
    {
        var rng = new Rng(2);
        for (int i = 0; i < PopulationSize; i++) Mixed.Randomize(_b.View<Mixed>(i), ref rng);
    }

    [Benchmark]
    public void Mutate()
    {
        var rng = new Rng(3);
        for (int i = 0; i < PopulationSize; i++) Mixed.Mutate(_b.View<Mixed>(i), _rate, ref rng);
    }

    /// <summary>Random parents from one buffer, children written sequentially into the other: the breeding access pattern.</summary>
    [Benchmark]
    public void Crossover()
    {
        var rng = new Rng(4);
        int n = PopulationSize;
        for (int i = 0; i < n; i++)
            Mixed.Crossover(_a.View<Mixed>(rng.NextInt(n)), _a.View<Mixed>(rng.NextInt(n)), _b.View<Mixed>(i), ref rng);
    }

    /// <summary>Random-source record copies, like elitism and the no-crossover path.</summary>
    [Benchmark]
    public void CopyRandom()
    {
        var rng = new Rng(5);
        int n = PopulationSize;
        for (int i = 0; i < n; i++) _a.CopyTo(rng.NextInt(n), _b, i);
    }

    [Benchmark]
    public void Evaluate() => _problem.Evaluate(_a, _scores, 0, PopulationSize);
}
