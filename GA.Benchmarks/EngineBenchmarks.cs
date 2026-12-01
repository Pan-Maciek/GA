using BenchmarkDotNet.Attributes;
using GA;

namespace GA.Benchmarks;

/// <summary>One generation (elitism, selection, crossover, mutation, evaluation) of the whole engine.</summary>
/// <remarks>The engine is built once and stepped repeatedly, so this is steady-state cost; allocations should stay ~0.</remarks>
[MemoryDiagnoser]
public class EngineBenchmarks
{
    private GeneticAlgorithm<Mixed> _mixed = null!;
    private GeneticAlgorithm<Wide> _wide = null!;

    [Params(256, 4096, 65536)]
    public int PopulationSize { get; set; }

    [Params(false, true)]
    public bool Parallel { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _mixed = GeneticAlgorithm.Create<Mixed>(o => o with { Seed = 1, PopulationSize = PopulationSize, Parallel = Parallel });
        _wide = GeneticAlgorithm.Create<Wide>(o => o with { Seed = 1, PopulationSize = PopulationSize, Parallel = Parallel });
    }

    [Benchmark] public void StepMixed() => _mixed.Step();
    [Benchmark] public void StepWide() => _wide.Step();
}

/// <summary>Construction: allocates both population buffers, randomizes and evaluates the first generation.</summary>
[MemoryDiagnoser]
public class CreateBenchmarks
{
    [Params(4096)]
    public int PopulationSize { get; set; }

    [Benchmark]
    public GeneticAlgorithm<Mixed> CreateMixed()
        => GeneticAlgorithm.Create<Mixed>(o => o with { Seed = 1, PopulationSize = PopulationSize, Parallel = false });
}
